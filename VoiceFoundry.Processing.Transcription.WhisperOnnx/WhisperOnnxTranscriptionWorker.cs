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

            var transcripts = new List<TranscriptSegment>(turns.Count);
            foreach (var turn in turns)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var features = WhisperFeatureExtractor.Extract(
                    arguments.InputAudio.Path,
                    turn.StartSeconds,
                    turn.EndSeconds);
                var encoderOutput = encoder.RunFloat32(new[]
                {
                    NativeTensorInput.Float32(new long[] { 1, MelBins, EncoderFrames }, features),
                });
                var tokenIds = Generate(
                    decoder,
                    encoderOutput,
                    tokenizer,
                    arguments.Language,
                    arguments.MaxTokens,
                    vocabularySize,
                    cancellationToken);
                var text = tokenizer.Decode(tokenIds);
                transcripts.Add(new TranscriptSegment
                {
                    Id = $"transcript-{transcripts.Count:D4}",
                    StartSeconds = turn.StartSeconds,
                    EndSeconds = turn.EndSeconds,
                    Text = text,
                    Language = arguments.Language,
                    Words = Array.Empty<WordTiming>(),
                });
            }

            return await WriteResultAsync(arguments, transcripts, cancellationToken).ConfigureAwait(false);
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

    private static IReadOnlyList<int> Generate(
        CyhOrtModelSession decoder,
        NativeFloatTensor encoderOutput,
        WhisperTokenizer tokenizer,
        string language,
        int maxTokens,
        int vocabularySize,
        CancellationToken cancellationToken)
    {
        var prompt = tokenizer.CreatePrompt(language).Select(value => checked((int)value)).ToList();
        var generated = new List<int>();
        for (var step = 0; step < maxTokens; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var inputIds = prompt.Concat(generated).Select(value => (long)value).ToArray();
            var inputs = decoder.Inputs.Select(input => input.Name switch
            {
                "input_ids" => NativeTensorInput.Int64(new long[] { 1, inputIds.Length }, inputIds),
                "encoder_hidden_states" => NativeTensorInput.Float32(encoderOutput.Shape, encoderOutput.Data),
                _ => throw new InvalidDataException($"The non-merged Whisper decoder has unexpected input '{input.Name}'."),
            }).ToArray();
            var result = decoder.RunFloat32(inputs);
            var sequenceLength = result.Shape.Count >= 2 && result.Shape[^2] > 0
                ? checked((int)result.Shape[^2])
                : inputIds.Length;
            if (result.Data.Length < sequenceLength * vocabularySize)
                throw new InvalidDataException("The Whisper decoder returned fewer logits than its declared shape.");

            var offset = checked((sequenceLength - 1) * vocabularySize);
            var nextToken = ArgMax(result.Data, offset, vocabularySize, tokenizer.SuppressedTokens);
            if (nextToken == tokenizer.EosToken)
                break;
            generated.Add(nextToken);
        }
        return generated;
    }

    private static int ArgMax(float[] values, int offset, int count, IReadOnlySet<int> suppressed)
    {
        var bestToken = 0;
        var bestValue = float.NegativeInfinity;
        for (var token = 0; token < count; token++)
        {
            if (suppressed.Contains(token))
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
        CancellationToken cancellationToken)
    {
        var outputPath = Path.GetFullPath(arguments.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await using var stream = File.Create(outputPath);
        await JsonSerializer.SerializeAsync(stream, transcripts, JsonOptions, cancellationToken).ConfigureAwait(false);
        return WorkerResult<IReadOnlyList<TranscriptSegment>>.Completed(
            transcripts,
            $"Whisper ONNX produced {transcripts.Count} coarse transcript segment(s). Word alignment remains an explicit follow-up stage.");
    }
}
