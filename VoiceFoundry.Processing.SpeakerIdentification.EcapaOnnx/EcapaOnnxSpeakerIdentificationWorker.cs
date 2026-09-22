using System.Text.Json;
using CyhOrtAdapter.Native;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Processing.Shared.Audio;

namespace VoiceFoundry.Processing.SpeakerIdentification.EcapaOnnx;

/// <summary>Identifies diarized turns with the selected ECAPA-TDNN ONNX embedding model.</summary>
public sealed class EcapaOnnxSpeakerIdentificationWorker : ISpeakerIdentificationWorker
{
    private const int SampleRate = 16_000;
    private const int MelBins = 80;
    private const int EmbeddingSize = 192;
    private const int MinimumClipSamples = SampleRate;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IOnnxSessionFactory _sessionFactory;

    public EcapaOnnxSpeakerIdentificationWorker()
        : this(new ConfiguredOnnxSessionFactory(OnnxSessionPolicy.CpuOnly))
    {
    }

    public EcapaOnnxSpeakerIdentificationWorker(IOnnxSessionFactory sessionFactory)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
    }

    public string Name => "speaker-identification.ecapa-onnx";

    public PipelineStage Stage => PipelineStage.SpeakerIdentification;

    public async Task<WorkerResult<IReadOnlyList<SpeakerMatch>>> RunAsync(
        SpeakerIdentificationArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        try
        {
            ValidateArguments(arguments);
            using var session = _sessionFactory.Create(
                arguments.ModelPath!,
                OnnxSessionProfiles.SpeakerIdentification,
                "VoiceFoundry.SpeakerIdentification");
            var outputSize = ValidateModel(session);
            var audioCache = new Dictionary<string, float[]>(StringComparer.OrdinalIgnoreCase);
            var enrollmentEmbeddings = new List<float[]>(arguments.EnrollmentAudio.Count);
            foreach (var enrollmentAudio in arguments.EnrollmentAudio)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var samples = LoadAudio(enrollmentAudio.Path, audioCache);
                enrollmentEmbeddings.Add(Embed(session, samples, outputSize));
            }

            var enrollment = AverageEmbeddings(enrollmentEmbeddings);
            var inputSamples = LoadAudio(arguments.InputAudio.Path, audioCache);
            var embeddedTurns = new List<(SpeakerTurn Turn, float[] Embedding)>(arguments.SpeakerTurns.Count);
            foreach (var turn in arguments.SpeakerTurns)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var turnSamples = Slice(inputSamples, turn.StartSeconds, turn.EndSeconds);
                var turnEmbedding = Embed(session, turnSamples, outputSize);
                embeddedTurns.Add((turn, turnEmbedding));
            }

            IReadOnlyList<SpeakerMatch> matches;
            if (string.Equals(arguments.ScoringMode, "cluster_mean", StringComparison.OrdinalIgnoreCase))
            {
                matches = embeddedTurns
                    .GroupBy(item => item.Turn.Speaker, StringComparer.OrdinalIgnoreCase)
                    .SelectMany(cluster =>
                    {
                        var eligible = cluster.Where(item =>
                                item.Turn.EndSeconds - item.Turn.StartSeconds >= arguments.MinimumScoringDurationSeconds)
                            .ToArray();
                        if (eligible.Length == 0)
                            eligible = cluster.ToArray();
                        var clusterEmbedding = AverageEmbeddings(eligible.Select(item => item.Embedding).ToArray());
                        var similarity = Cosine(enrollment, clusterEmbedding);
                        return cluster.Select(item => new SpeakerMatch
                        {
                            SegmentId = item.Turn.Id,
                            TargetSpeaker = arguments.TargetSpeaker,
                            IsMatch = similarity >= arguments.Threshold,
                            Confidence = similarity,
                        });
                    })
                    .ToArray();
            }
            else
            {
                matches = embeddedTurns.Select(item =>
                {
                    var similarity = Cosine(enrollment, item.Embedding);
                    return new SpeakerMatch
                    {
                        SegmentId = item.Turn.Id,
                        TargetSpeaker = arguments.TargetSpeaker,
                        IsMatch = similarity >= arguments.Threshold,
                        Confidence = similarity,
                    };
                }).ToArray();
            }

            return await WriteResultAsync(arguments, matches, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<IReadOnlyList<SpeakerMatch>>.Failed(
                $"{Name} failed: {exception.Message}",
                exception.GetType().Name);
        }
    }

    private static void ValidateArguments(SpeakerIdentificationArguments arguments)
    {
        if (!string.Equals(arguments.Backend, "speechbrain_onnx", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"The ECAPA ONNX worker requires backend 'speechbrain_onnx', not '{arguments.Backend}'.");
        if (!string.Equals(arguments.Model, "spkrec-ecapa-voxceleb-onnx", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(arguments.Model, "losfen/spkrec-ecapa-voxceleb-onnx", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"The ECAPA ONNX worker requires model 'spkrec-ecapa-voxceleb-onnx', not '{arguments.Model}'.");
        if (string.IsNullOrWhiteSpace(arguments.ModelPath) || !File.Exists(arguments.ModelPath))
            throw new FileNotFoundException("The ECAPA ONNX model was not found.", arguments.ModelPath);
        if (string.IsNullOrWhiteSpace(arguments.InputAudio.Path) || !File.Exists(arguments.InputAudio.Path))
            throw new FileNotFoundException("The speaker-identification input audio was not found.", arguments.InputAudio.Path);
        if (arguments.EnrollmentAudio.Count == 0)
            throw new ArgumentException("At least one enrollment audio artifact is required.", nameof(arguments));
        if (arguments.SpeakerTurns.Any(turn => string.IsNullOrWhiteSpace(turn.Id)))
            throw new ArgumentException("Every speaker turn must have an identifier.", nameof(arguments));
        if (string.IsNullOrWhiteSpace(arguments.TargetSpeaker))
            throw new ArgumentException("A target speaker identifier is required.", nameof(arguments));
        if (string.IsNullOrWhiteSpace(arguments.OutputPath))
            throw new ArgumentException("A speaker-identification output path is required.", nameof(arguments));
        if (arguments.Threshold is < -1 or > 1)
            throw new ArgumentOutOfRangeException(nameof(arguments.Threshold));
        if (!string.Equals(arguments.ScoringMode, "turn", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(arguments.ScoringMode, "cluster_mean", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Speaker scoring mode must be 'turn' or 'cluster_mean'.", nameof(arguments));
        }
        if (arguments.MinimumScoringDurationSeconds <= 0 ||
            double.IsNaN(arguments.MinimumScoringDurationSeconds) ||
            double.IsInfinity(arguments.MinimumScoringDurationSeconds))
        {
            throw new ArgumentOutOfRangeException(nameof(arguments.MinimumScoringDurationSeconds));
        }
        if (string.Equals(arguments.ScoringMode, "cluster_mean", StringComparison.OrdinalIgnoreCase) &&
            arguments.SpeakerTurns.Any(turn => string.IsNullOrWhiteSpace(turn.Speaker)))
        {
            throw new ArgumentException("Cluster-mean scoring requires every speaker turn to have a speaker label.", nameof(arguments));
        }
    }

    internal static int ValidateModel(CyhOrtModelSession session)
    {
        if (session.Inputs.Count != 2)
            throw new InvalidDataException($"The ECAPA ONNX model must have two inputs; found {session.Inputs.Count}.");

        var featureInput = session.Inputs[0];
        var lengthInput = session.Inputs[1];
        if (featureInput.ElementType != NativeTensorElementType.Float32 || featureInput.Shape.Count != 3 || featureInput.Shape[^1] != MelBins)
            throw new InvalidDataException("The ECAPA ONNX input must be a float32 [batch,frames,80] tensor.");
        if (lengthInput.ElementType != NativeTensorElementType.Float32 || lengthInput.Shape.Count != 1)
            throw new InvalidDataException("The ECAPA ONNX length input must be a float32 [batch] tensor.");

        var output = session.Outputs.FirstOrDefault(value => value.ElementType == NativeTensorElementType.Float32 && value.Shape.Count >= 2);
        if (output is null)
            throw new InvalidDataException("The ECAPA ONNX model has no usable float32 embedding output.");

        var outputSize = output.Shape[^1] > 0 ? checked((int)output.Shape[^1]) : EmbeddingSize;
        if (outputSize != EmbeddingSize)
            throw new InvalidDataException($"The ECAPA ONNX embedding output must contain {EmbeddingSize} values, not {outputSize}.");
        return outputSize;
    }

    private static float[] LoadAudio(string path, IDictionary<string, float[]> cache)
    {
        var fullPath = Path.GetFullPath(path);
        if (cache.TryGetValue(fullPath, out var cached))
            return cached;

        var samples = WaveAudioReader.ReadMono(fullPath, out var sampleRate);
        var normalized = WaveAudioReader.ResampleLinear(samples, sampleRate, SampleRate);
        cache[fullPath] = normalized;
        return normalized;
    }

    private static float[] Slice(float[] samples, double startSeconds, double endSeconds)
    {
        if (startSeconds < 0 || endSeconds <= startSeconds)
            throw new ArgumentException("Speaker turns must have a positive, non-negative interval.");

        var start = Math.Clamp((int)Math.Floor(startSeconds * SampleRate), 0, samples.Length);
        var end = Math.Clamp((int)Math.Ceiling(endSeconds * SampleRate), start, samples.Length);
        var length = Math.Max(MinimumClipSamples, end - start);
        var clip = new float[length];
        Array.Copy(samples, start, clip, 0, Math.Min(end - start, clip.Length));
        return clip;
    }

    private static float[] Embed(CyhOrtModelSession session, float[] samples, int outputSize)
    {
        var features = SpeechBrainFilterBank.Compute(samples);
        var frames = features.Length / MelBins;
        var result = session.RunFloat32(new[]
        {
            new NativeFloatTensorInput(new long[] { 1, frames, MelBins }, features),
            new NativeFloatTensorInput(new long[] { 1 }, new[] { 1f }),
        });
        if (result.Data.Length < outputSize)
            throw new InvalidDataException($"The ECAPA ONNX model returned {result.Data.Length} values; expected at least {outputSize}.");

        var embedding = result.Data[..outputSize].ToArray();
        Normalize(embedding);
        return embedding;
    }

    private static float[] AverageEmbeddings(IReadOnlyList<float[]> embeddings)
    {
        var average = new float[EmbeddingSize];
        foreach (var embedding in embeddings)
            for (var index = 0; index < average.Length; index++)
                average[index] += embedding[index];
        for (var index = 0; index < average.Length; index++)
            average[index] /= embeddings.Count;
        Normalize(average);
        return average;
    }

    private static double Cosine(float[] left, float[] right)
    {
        var value = 0.0;
        for (var index = 0; index < left.Length; index++)
            value += left[index] * right[index];
        return Math.Clamp(value, -1, 1);
    }

    private static void Normalize(float[] vector)
    {
        var length = Math.Sqrt(vector.Sum(value => value * value));
        if (length <= double.Epsilon)
            throw new InvalidDataException("The ECAPA ONNX model returned a zero vector.");
        for (var index = 0; index < vector.Length; index++)
            vector[index] /= (float)length;
    }

    private static async Task<WorkerResult<IReadOnlyList<SpeakerMatch>>> WriteResultAsync(
        SpeakerIdentificationArguments arguments,
        IReadOnlyList<SpeakerMatch> matches,
        CancellationToken cancellationToken)
    {
        var outputPath = Path.GetFullPath(arguments.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await using var stream = File.Create(outputPath);
        await JsonSerializer.SerializeAsync(stream, matches, JsonOptions, cancellationToken).ConfigureAwait(false);
        return WorkerResult<IReadOnlyList<SpeakerMatch>>.Completed(
            matches,
            $"ECAPA ONNX identification produced {matches.Count} speaker match result(s).");
    }
}
