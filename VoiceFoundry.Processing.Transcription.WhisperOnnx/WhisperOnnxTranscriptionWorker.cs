using System.Security.Cryptography;
using System.Text.Json;
using CyhOrtAdapter.Native;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Transcription.WhisperOnnx;

/// <summary>Runs greedy Whisper transcription through the local ONNX encoder and decoder graphs.</summary>
public sealed class WhisperOnnxTranscriptionWorker : ITranscriptionWorker
{
    private const int MelBins = 128;
    private const int EncoderFrames = 3000;
    private const int EncoderHiddenSize = 1280;
    private const int CheckpointVersion = 1;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IOnnxSessionFactory _sessionFactory;

    public WhisperOnnxTranscriptionWorker()
        : this(new ConfiguredOnnxSessionFactory(OnnxSessionPolicy.CpuOnly))
    {
    }

    public WhisperOnnxTranscriptionWorker(IOnnxSessionFactory sessionFactory)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
    }

    public string Name => "transcription.whisper-onnx";

    public PipelineStage Stage => PipelineStage.Transcribe;

    public async Task<WorkerResult<IReadOnlyList<TranscriptSegment>>> RunAsync(
        TranscriptionArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        try
        {
            ValidateArguments(arguments);
            var layout = WhisperModelLayout.Resolve(arguments.ModelPath!);
            var tokenizer = WhisperTokenizer.Load(layout);
            using var encoder = _sessionFactory.Create(
                layout.EncoderPath,
                OnnxSessionProfiles.TranscriptionEncoder,
                "VoiceFoundry.WhisperEncoder");
            using var decoder = _sessionFactory.Create(
                layout.DecoderPath,
                OnnxSessionProfiles.TranscriptionDecoder,
                "VoiceFoundry.WhisperDecoder");
            ValidateEncoder(encoder);
            var vocabularySize = ValidateDecoder(decoder);
            var turns = arguments.SpeakerTurns.Count == 0
                ? new[]
                {
                    new SpeakerTurn
                    {
                        Id = "full-audio",
                        StartSeconds = 0,
                        EndSeconds = arguments.InputAudio.Duration.TotalSeconds,
                        Speaker = "unknown",
                    },
                }
                : arguments.SpeakerTurns;

            var checkpoint = await CreateCheckpointAsync(arguments, layout, encoder, decoder, turns, cancellationToken)
                .ConfigureAwait(false);
            var transcripts = checkpoint is null
                ? new List<TranscriptSegment>(turns.Count)
                : await LoadCheckpointAsync(checkpoint, turns, cancellationToken).ConfigureAwait(false);
            var resumedCount = transcripts.Count;
            float[]? samples = null;

            for (var batchStart = transcripts.Count; batchStart < turns.Count; batchStart += arguments.BatchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                samples ??= WhisperFeatureExtractor.LoadAudio(arguments.InputAudio.Path);
                var batchCount = Math.Min(arguments.BatchSize, turns.Count - batchStart);
                var features = new float[checked(batchCount * MelBins * EncoderFrames)];
                for (var batchIndex = 0; batchIndex < batchCount; batchIndex++)
                {
                    var turn = turns[batchStart + batchIndex];
                    WhisperFeatureExtractor.ExtractInto(
                        samples,
                        turn.StartSeconds,
                        turn.EndSeconds,
                        features,
                        batchIndex * MelBins * EncoderFrames);
                }

                var encoderOutput = encoder.RunFloat32(new[]
                {
                    NativeTensorInput.Float32(new long[] { batchCount, MelBins, EncoderFrames }, features),
                });
                ValidateEncoderOutput(encoderOutput, batchCount);
                var batchTokenIds = GenerateBatch(
                    decoder,
                    encoderOutput,
                    tokenizer,
                    arguments.Language,
                    arguments.MaxTokens,
                    vocabularySize,
                    batchCount,
                    cancellationToken);
                for (var batchIndex = 0; batchIndex < batchCount; batchIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var turn = turns[batchStart + batchIndex];
                    var text = tokenizer.Decode(batchTokenIds[batchIndex]);
                    transcripts.Add(new TranscriptSegment
                    {
                        Id = $"transcript-{transcripts.Count:D4}",
                        StartSeconds = turn.StartSeconds,
                        EndSeconds = turn.EndSeconds,
                        Text = text,
                        Language = arguments.Language,
                        Words = Array.Empty<WordTiming>(),
                    });
                    if (checkpoint is not null)
                    {
                        await WriteCheckpointAsync(
                            checkpoint,
                            transcripts,
                            turns.Count,
                            CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }

            var result = await WriteResultAsync(arguments, transcripts, resumedCount, cancellationToken).ConfigureAwait(false);
            if (checkpoint is not null)
                TryDeleteCheckpoint(checkpoint.Path);
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<IReadOnlyList<TranscriptSegment>>.Failed(
                $"{Name} failed: {exception.Message}",
                exception.GetType().Name);
        }
    }

    private static void ValidateArguments(TranscriptionArguments arguments)
    {
        if (!string.Equals(arguments.Backend, "whisper_onnx", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(arguments.Backend, "whisperx", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"The Whisper ONNX worker requires backend 'whisper_onnx', not '{arguments.Backend}'.");
        if (string.IsNullOrWhiteSpace(arguments.ModelPath))
            throw new ArgumentException("A Whisper model directory is required.", nameof(arguments));
        if (!File.Exists(arguments.InputAudio.Path))
            throw new FileNotFoundException("The transcription input audio was not found.", arguments.InputAudio.Path);
        if (string.IsNullOrWhiteSpace(arguments.OutputPath))
            throw new ArgumentException("A transcription output path is required.", nameof(arguments));
        if (string.IsNullOrWhiteSpace(arguments.Language))
            throw new ArgumentException("A Whisper language code is required for M6.", nameof(arguments));
        if (arguments.MaxTokens <= 0 || arguments.MaxTokens > 447)
            throw new ArgumentOutOfRangeException(nameof(arguments.MaxTokens), "MaxTokens must be between 1 and 447.");
        if (arguments.BatchSize <= 0 || arguments.BatchSize > 16)
            throw new ArgumentOutOfRangeException(nameof(arguments.BatchSize), "BatchSize must be between 1 and 16.");
        foreach (var turn in arguments.SpeakerTurns)
        {
            if (string.IsNullOrWhiteSpace(turn.Id) || turn.StartSeconds < 0 || turn.EndSeconds <= turn.StartSeconds)
                throw new ArgumentException("Every speaker turn must have a non-empty id and positive interval.", nameof(arguments));
        }
    }

    internal static void ValidateEncoder(CyhOrtModelSession session)
    {
        if (session.Inputs.Count != 1 || session.Inputs[0].Name != "input_features" ||
            session.Inputs[0].ElementType != NativeTensorElementType.Float32 ||
            session.Inputs[0].Shape.Count != 3)
            throw new InvalidDataException("The Whisper encoder must accept float32 input_features with rank 3.");

        var output = session.Outputs.FirstOrDefault(value => value.ElementType == NativeTensorElementType.Float32);
        if (output is null || output.Shape.Count != 3)
            throw new InvalidDataException("The Whisper encoder has no rank-3 float32 hidden-state output.");
    }

    internal static int ValidateDecoder(CyhOrtModelSession session)
    {
        var inputIds = session.Inputs.FirstOrDefault(value => value.Name == "input_ids");
        var hiddenStates = session.Inputs.FirstOrDefault(value => value.Name == "encoder_hidden_states");
        if (inputIds is null || inputIds.ElementType != NativeTensorElementType.Int64 ||
            hiddenStates is null || hiddenStates.ElementType != NativeTensorElementType.Float32)
            throw new InvalidDataException("The Whisper decoder must accept int64 input_ids and float32 encoder_hidden_states.");

        var logits = session.Outputs.FirstOrDefault(value => value.Name == "logits");
        if (logits is null || logits.ElementType != NativeTensorElementType.Float32 || logits.Shape.Count != 3)
            throw new InvalidDataException("The Whisper decoder has no rank-3 float32 logits output.");
        return logits.Shape[^1] > 0 ? checked((int)logits.Shape[^1]) : 51_866;
    }

    private static void ValidateEncoderOutput(NativeFloatTensor output, int batchCount)
    {
        if (output.Shape.Count != 3 || output.Shape[0] != batchCount || output.Shape[2] != EncoderHiddenSize)
            throw new InvalidDataException(
                $"The Whisper encoder returned [{string.Join(',', output.Shape)}], expected [{batchCount},*,{EncoderHiddenSize}].");
        var expectedLength = checked((int)(output.Shape[0] * output.Shape[1] * output.Shape[2]));
        if (output.Data.Length != expectedLength)
            throw new InvalidDataException("The Whisper encoder output length does not match its declared shape.");
    }

    private static IReadOnlyList<IReadOnlyList<int>> GenerateBatch(
        CyhOrtModelSession decoder,
        NativeFloatTensor encoderOutput,
        WhisperTokenizer tokenizer,
        string language,
        int maxTokens,
        int vocabularySize,
        int batchCount,
        CancellationToken cancellationToken)
    {
        var prompt = tokenizer.CreatePrompt(language).Select(value => checked((int)value)).ToList();
        var sequences = Enumerable.Range(0, batchCount).Select(_ => new List<int>(prompt)).ToArray();
        var generated = Enumerable.Range(0, batchCount).Select(_ => new List<int>()).ToArray();
        var completed = new bool[batchCount];
        for (var step = 0; step < maxTokens; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var inputLength = sequences[0].Count;
            var inputIds = new long[checked(batchCount * inputLength)];
            for (var batchIndex = 0; batchIndex < batchCount; batchIndex++)
            {
                for (var tokenIndex = 0; tokenIndex < inputLength; tokenIndex++)
                    inputIds[batchIndex * inputLength + tokenIndex] = sequences[batchIndex][tokenIndex];
            }
            var inputs = decoder.Inputs.Select(input => input.Name switch
            {
                "input_ids" => NativeTensorInput.Int64(new long[] { batchCount, inputLength }, inputIds),
                "encoder_hidden_states" => NativeTensorInput.Float32(encoderOutput.Shape, encoderOutput.Data),
                _ => throw new InvalidDataException($"The non-merged Whisper decoder has unexpected input '{input.Name}'."),
            }).ToArray();
            var result = decoder.RunFloat32(inputs);
            if (result.Shape.Count != 3 || result.Shape[0] != batchCount || result.Shape[2] != vocabularySize)
                throw new InvalidDataException(
                    $"The Whisper decoder returned [{string.Join(',', result.Shape)}], expected [{batchCount},*,{vocabularySize}].");
            var sequenceLength = checked((int)result.Shape[1]);
            if (sequenceLength < inputLength || result.Data.Length < batchCount * sequenceLength * vocabularySize)
                throw new InvalidDataException("The Whisper decoder returned fewer logits than its declared shape.");

            for (var batchIndex = 0; batchIndex < batchCount; batchIndex++)
            {
                if (completed[batchIndex])
                {
                    sequences[batchIndex].Add(tokenizer.EosToken);
                    continue;
                }

                var offset = checked((batchIndex * sequenceLength + sequenceLength - 1) * vocabularySize);
                var nextToken = ArgMax(
                    result.Data,
                    offset,
                    vocabularySize,
                    tokenizer.SuppressedTokens,
                    step == 0 ? tokenizer.BeginSuppressedTokens : null);
                sequences[batchIndex].Add(nextToken);
                if (nextToken == tokenizer.EosToken)
                    completed[batchIndex] = true;
                else
                    generated[batchIndex].Add(nextToken);
            }
            if (completed.All(value => value))
                break;
        }
        return generated;
    }

    private static int ArgMax(
        float[] values,
        int offset,
        int count,
        IReadOnlySet<int> suppressed,
        IReadOnlySet<int>? beginSuppressed)
    {
        var bestToken = 0;
        var bestValue = float.NegativeInfinity;
        for (var token = 0; token < count; token++)
        {
            if (suppressed.Contains(token) || beginSuppressed?.Contains(token) == true)
                continue;
            var value = values[offset + token];
            if (value > bestValue)
            {
                bestValue = value;
                bestToken = token;
            }
        }
        return bestToken;
    }

    private static async Task<WorkerResult<IReadOnlyList<TranscriptSegment>>> WriteResultAsync(
        TranscriptionArguments arguments,
        IReadOnlyList<TranscriptSegment> transcripts,
        int resumedCount,
        CancellationToken cancellationToken)
    {
        var outputPath = Path.GetFullPath(arguments.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await WriteJsonAtomicallyAsync(outputPath, transcripts, cancellationToken).ConfigureAwait(false);
        var resumeMessage = resumedCount == 0 ? string.Empty : $" Resumed {resumedCount} segment(s) from a compatible checkpoint.";
        return WorkerResult<IReadOnlyList<TranscriptSegment>>.Completed(
            transcripts,
            $"Whisper ONNX produced {transcripts.Count} coarse transcript segment(s) with encoder batch size {arguments.BatchSize}.{resumeMessage} Word alignment remains an explicit follow-up stage.");
    }

    private static async Task<TranscriptionCheckpoint?> CreateCheckpointAsync(
        TranscriptionArguments arguments,
        WhisperModelLayout layout,
        CyhOrtModelSession encoder,
        CyhOrtModelSession decoder,
        IReadOnlyList<SpeakerTurn> turns,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(arguments.CheckpointDirectory))
            return null;

        var identitySource = new
        {
            Version = CheckpointVersion,
            Preprocessing = "whisper-slaney-128-v1",
            Decoding = "greedy-no-timestamps-v2",
            Audio = await CreateAudioFingerprintAsync(arguments.InputAudio, cancellationToken).ConfigureAwait(false),
            Models = GetModelFiles(layout).Select(CreateFileFingerprint).ToArray(),
            EncoderProvider = new { encoder.ExecutionProvider.ProviderName, encoder.ExecutionProvider.Device },
            DecoderProvider = new { decoder.ExecutionProvider.ProviderName, decoder.ExecutionProvider.Device },
            arguments.Language,
            arguments.BatchSize,
            arguments.MaxTokens,
            Turns = turns.Select(turn => new { turn.Id, turn.StartSeconds, turn.EndSeconds, turn.Speaker }).ToArray(),
        };
        var identity = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(identitySource, JsonOptions)))
            .ToLowerInvariant();
        var directory = Path.GetFullPath(arguments.CheckpointDirectory);
        return new TranscriptionCheckpoint(Path.Combine(directory, $"{identity}.json"), identity);
    }

    private static async Task<object> CreateAudioFingerprintAsync(AudioArtifact audio, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(audio.ContentHash))
            return new { ContentHash = audio.ContentHash };
        await using var stream = File.OpenRead(audio.Path);
        var contentHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false))
            .ToLowerInvariant();
        return new { ContentHash = contentHash };
    }

    private static IEnumerable<string> GetModelFiles(WhisperModelLayout layout)
    {
        yield return layout.EncoderPath;
        var encoderDataPath = layout.EncoderPath + "_data";
        if (File.Exists(encoderDataPath))
            yield return encoderDataPath;
        yield return layout.DecoderPath;
        yield return layout.VocabularyPath;
        yield return layout.GenerationConfigPath;
    }

    private static object CreateFileFingerprint(string path)
    {
        var info = new FileInfo(path);
        return new { Path = info.FullName, info.Length, LastWriteTicks = info.LastWriteTimeUtc.Ticks };
    }

    private static async Task<List<TranscriptSegment>> LoadCheckpointAsync(
        TranscriptionCheckpoint checkpoint,
        IReadOnlyList<SpeakerTurn> turns,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(checkpoint.Path))
            return new List<TranscriptSegment>(turns.Count);

        try
        {
            await using var stream = File.OpenRead(checkpoint.Path);
            var document = await JsonSerializer.DeserializeAsync<CheckpointDocument>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            var completedTurnCount = document?.CompletedTurnCount ?? document?.Segments.Count;
            var totalTurnCount = document?.TotalTurnCount ?? turns.Count;
            if (document is null || document.Version != CheckpointVersion || document.Identity != checkpoint.Identity ||
                totalTurnCount != turns.Count || completedTurnCount != document.Segments.Count ||
                document.Segments.Count > turns.Count)
                return new List<TranscriptSegment>(turns.Count);

            for (var index = 0; index < document.Segments.Count; index++)
            {
                var segment = document.Segments[index];
                var turn = turns[index];
                if (segment.Id != $"transcript-{index:D4}" ||
                    segment.StartSeconds != turn.StartSeconds || segment.EndSeconds != turn.EndSeconds)
                    return new List<TranscriptSegment>(turns.Count);
            }
            return new List<TranscriptSegment>(document.Segments);
        }
        catch (JsonException)
        {
            return new List<TranscriptSegment>(turns.Count);
        }
    }

    private static Task WriteCheckpointAsync(
        TranscriptionCheckpoint checkpoint,
        IReadOnlyList<TranscriptSegment> transcripts,
        int totalTurnCount,
        CancellationToken cancellationToken) =>
        WriteJsonAtomicallyAsync(
            checkpoint.Path,
            new CheckpointDocument
            {
                Version = CheckpointVersion,
                Identity = checkpoint.Identity,
                CompletedTurnCount = transcripts.Count,
                TotalTurnCount = totalTurnCount,
                UpdatedAt = DateTimeOffset.UtcNow,
                Segments = transcripts.ToArray(),
            },
            cancellationToken);

    private static async Task WriteJsonAtomicallyAsync<T>(string path, T value, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, value, JsonOptions, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static void TryDeleteCheckpoint(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record TranscriptionCheckpoint(string Path, string Identity);

    private sealed record CheckpointDocument
    {
        public required int Version { get; init; }
        public required string Identity { get; init; }
        public int? CompletedTurnCount { get; init; }
        public int? TotalTurnCount { get; init; }
        public DateTimeOffset? UpdatedAt { get; init; }
        public IReadOnlyList<TranscriptSegment> Segments { get; init; } = Array.Empty<TranscriptSegment>();
    }
}
