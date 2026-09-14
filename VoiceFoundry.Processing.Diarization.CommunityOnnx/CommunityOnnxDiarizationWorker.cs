using System.Text.Json;
using CyhOrtAdapter.Native;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Processing.Shared.Audio;

namespace VoiceFoundry.Processing.Diarization.CommunityOnnx;

/// <summary>
/// Runs the Community-1 ONNX segmentation and WeSpeaker embedding models.
/// The model artifacts are supplied explicitly; clustering and timeline stitching remain in this adapter.
/// </summary>
public sealed class CommunityOnnxDiarizationWorker : IDiarizationWorker
{
    private const int SampleRate = 16_000;
    private const int SegmentationSamples = 160_000;
    private const int SegmentationStride = 80_000;
    private const int SegmentationFrames = 589;
    private const int PowersetClasses = 7;
    private const int EmbeddingFrames = 500;
    private const int EmbeddingSamples = 80_240;
    private const int EmbeddingSize = 256;
    private const int MinimumEmbeddingSamples = SampleRate * 2;
    private const double MergeGapSeconds = 0.15;
    private const double OverlapSeconds = 0.02;
    private static readonly int[][] PowersetSpeakers =
    {
        Array.Empty<int>(),
        new[] { 0 },
        new[] { 1 },
        new[] { 2 },
        new[] { 0, 1 },
        new[] { 0, 2 },
        new[] { 1, 2 },
    };
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IOnnxSessionFactory _sessionFactory;

    public CommunityOnnxDiarizationWorker()
        : this(new ConfiguredOnnxSessionFactory(OnnxSessionPolicy.CpuOnly))
    {
    }

    public CommunityOnnxDiarizationWorker(IOnnxSessionFactory sessionFactory)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
    }

    public string Name => "diarization.community1-onnx";

    public PipelineStage Stage => PipelineStage.Diarize;

    public async Task<WorkerResult<IReadOnlyList<SpeakerTurn>>> RunAsync(
        DiarizationArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        try
        {
            ValidateArguments(arguments);
            var samples = Load16KMono(arguments.InputAudio.Path);
            using var segmentation = _sessionFactory.Create(
                arguments.SegmentationModelPath!,
                OnnxSessionProfiles.DiarizationSegmentation,
                "VoiceFoundry.DiarizationSegmentation");
            using var embedding = _sessionFactory.Create(
                arguments.EmbeddingModelPath!,
                OnnxSessionProfiles.DiarizationEmbedding,
                "VoiceFoundry.DiarizationEmbedding");
            ValidateSegmentationModel(segmentation);
            ValidateEmbeddingModel(embedding);

            if (arguments.SpeechIntervals.Count == 0)
                return await WriteResultAsync(arguments, Array.Empty<SpeakerTurn>(), cancellationToken).ConfigureAwait(false);

            var tracks = DetectTracks(segmentation, samples, arguments.SpeechIntervals, cancellationToken);
            var embeddedTracks = EmbedTracks(embedding, tracks, cancellationToken);
            var clusters = Cluster(embeddedTracks, arguments.EmbeddingDistanceThreshold);
            var turns = BuildTurns(embeddedTracks, arguments.SpeechIntervals);
            ValidateSpeakerCount(turns, arguments);
            return await WriteResultAsync(arguments, turns, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<IReadOnlyList<SpeakerTurn>>.Failed(
                $"{Name} failed: {exception.Message}",
                exception.GetType().Name);
        }
    }

    private static void ValidateArguments(DiarizationArguments arguments)
    {
        if (!string.Equals(arguments.Backend, "community1_onnx", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"The ONNX diarization worker requires backend 'community1_onnx', not '{arguments.Backend}'.");
        if (!string.Equals(arguments.Model, "speaker-diarization-community-1-onnx", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"The ONNX diarization worker requires model 'speaker-diarization-community-1-onnx', not '{arguments.Model}'.");
        if (string.IsNullOrWhiteSpace(arguments.SegmentationModelPath) || !File.Exists(arguments.SegmentationModelPath))
            throw new FileNotFoundException("The Community-1 segmentation ONNX model was not found.", arguments.SegmentationModelPath);
        if (string.IsNullOrWhiteSpace(arguments.EmbeddingModelPath) || !File.Exists(arguments.EmbeddingModelPath))
            throw new FileNotFoundException("The Community-1 embedding ONNX model was not found.", arguments.EmbeddingModelPath);
        if (string.IsNullOrWhiteSpace(arguments.InputAudio.Path) || !File.Exists(arguments.InputAudio.Path))
            throw new FileNotFoundException("The diarization input audio was not found.", arguments.InputAudio.Path);
        if (string.IsNullOrWhiteSpace(arguments.OutputPath))
            throw new ArgumentException("A diarization output path is required.", nameof(arguments));
        if (arguments.EmbeddingDistanceThreshold is <= 0 or >= 2)
            throw new ArgumentOutOfRangeException(nameof(arguments.EmbeddingDistanceThreshold));
    }

    internal static void ValidateSegmentationModel(CyhOrtModelSession session)
    {
        if (session.Inputs.Count != 1)
            throw new InvalidDataException($"The Community-1 segmentation model must have exactly one input; found {session.Inputs.Count}.");

        var input = session.Inputs[0];
        if (input.ElementType != NativeTensorElementType.Float32 || input.Shape.Count != 3)
            throw new InvalidDataException("The Community-1 segmentation input must be a float32 rank-three tensor.");

        var output = session.Outputs.FirstOrDefault(value => value.Shape.Count == 3 && value.Shape[^1] == PowersetClasses);
        if (output is null || output.ElementType != NativeTensorElementType.Float32)
            throw new InvalidDataException("The Community-1 segmentation output must be a float32 [batch,frames,7] tensor.");
    }

    internal static void ValidateEmbeddingModel(CyhOrtModelSession session)
    {
        if (session.Inputs.Count != 1)
            throw new InvalidDataException($"The Community-1 embedding model must have exactly one input; found {session.Inputs.Count}.");

        var input = session.Inputs[0];
        if (input.ElementType != NativeTensorElementType.Float32 || input.Shape.Count != 3 || input.Shape[^1] != 80)
            throw new InvalidDataException("The Community-1 embedding input must be a float32 [batch,frames,80] tensor.");

        var output = session.Outputs.FirstOrDefault(value => value.Shape.Count == 2 && value.Shape[^1] == EmbeddingSize);
        if (output is null || output.ElementType != NativeTensorElementType.Float32)
            throw new InvalidDataException("The Community-1 embedding output must be a float32 [batch,256] tensor.");
    }

    private static float[] Load16KMono(string path)
    {
        var samples = WaveAudioReader.ReadMono(path, out var sampleRate);
        var resampled = WaveAudioReader.ResampleLinear(samples, sampleRate, SampleRate);
        var sourceDuration = samples.LongLength / (double)sampleRate;
        var resampledDuration = resampled.LongLength / (double)SampleRate;
        if (Math.Abs(sourceDuration - resampledDuration) > 1.0 / SampleRate)
        {
            throw new InvalidDataException(
                $"The 16 kHz diarization waveform duration ({resampledDuration:F3}s) does not match the source duration ({sourceDuration:F3}s).");
        }

        return resampled;
    }

    private static IReadOnlyList<LocalTrack> DetectTracks(
        CyhOrtModelSession session,
        float[] samples,
        IReadOnlyList<SpeechInterval> speechIntervals,
        CancellationToken cancellationToken)
    {
        var tracks = new List<LocalTrack>();
        var windowCount = Math.Max(1, (samples.Length + SegmentationStride - 1) / SegmentationStride);
        var input = new float[SegmentationSamples];
        var inputShape = new long[] { 1, 1, SegmentationSamples };

        for (var windowIndex = 0; windowIndex < windowCount; windowIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = windowIndex * SegmentationStride;
            Array.Clear(input);
            Array.Copy(samples, start, input, 0, Math.Min(SegmentationSamples, samples.Length - start));
            var result = session.RunFloat32(input, inputShape);
            var output = session.Outputs.First(value => value.Shape.Count == 3 && value.Shape[^1] == PowersetClasses);
            var frames = output.Shape[1] > 0 ? checked((int)output.Shape[1]) : SegmentationFrames;
            if (result.Data.Length != frames * PowersetClasses)
                throw new InvalidDataException("The segmentation output has an unexpected element count.");

            for (var localSpeaker = 0; localSpeaker < 3; localSpeaker++)
            {
                var track = new LocalTrack();
                for (var frame = 0; frame < frames; frame++)
                {
                    var classIndex = ArgMax(result.Data, frame * PowersetClasses, PowersetClasses);
                    if (!PowersetSpeakers[classIndex].Contains(localSpeaker))
                        continue;

                    var frameStart = start / (double)SampleRate + frame * (SegmentationSamples / (double)SampleRate) / frames;
                    var frameEnd = start / (double)SampleRate + (frame + 1) * (SegmentationSamples / (double)SampleRate) / frames;
                    if (!OverlapsSpeech(frameStart, frameEnd, speechIntervals))
                        continue;

                    track.Segments.Add(new TrackSegment(frameStart, frameEnd));
                    if (PowersetSpeakers[classIndex].Length == 1)
                    {
                        var audioStart = Math.Clamp(start + (int)Math.Round(frame * SegmentationSamples / (double)frames), 0, samples.Length);
                        var audioEnd = Math.Clamp(start + (int)Math.Round((frame + 1) * SegmentationSamples / (double)frames), audioStart, samples.Length);
                        for (var sample = audioStart; sample < audioEnd; sample++)
                            track.SoloAudio.Add(samples[sample]);
                    }
                }

                if (track.SoloAudio.Count >= MinimumEmbeddingSamples && track.Segments.Count > 0)
                    tracks.Add(track);
            }
        }

        return tracks;
    }

    private static IReadOnlyList<EmbeddedTrack> EmbedTracks(
        CyhOrtModelSession session,
        IReadOnlyList<LocalTrack> tracks,
        CancellationToken cancellationToken)
    {
        var embedded = new List<EmbeddedTrack>(tracks.Count);
        var inputShape = new long[] { 1, EmbeddingFrames, 80 };
        foreach (var track in tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var audio = new float[EmbeddingSamples];
            var copyLength = Math.Min(audio.Length, track.SoloAudio.Count);
            var copyStart = Math.Max(0, (track.SoloAudio.Count - copyLength) / 2);
            for (var index = 0; index < copyLength; index++)
                audio[index] = track.SoloAudio[copyStart + index];

            var features = KaldiFilterBank.Compute(audio, EmbeddingFrames);
            var result = session.RunFloat32(features, inputShape);
            if (result.Data.Length < EmbeddingSize)
                throw new InvalidDataException("The embedding output has fewer than 256 values.");

            var vector = result.Data[..EmbeddingSize].ToArray();
            Normalize(vector);
            embedded.Add(new EmbeddedTrack(track.Segments, vector));
        }
        return embedded;
    }

    private static List<SpeakerCluster> Cluster(IReadOnlyList<EmbeddedTrack> tracks, double distanceThreshold)
    {
        var clusters = new List<SpeakerCluster>();
        foreach (var track in tracks)
        {
            var bestIndex = -1;
            var bestDistance = double.MaxValue;
            for (var index = 0; index < clusters.Count; index++)
            {
                var distance = 1 - Dot(track.Embedding, clusters[index].Centroid);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestIndex = index;
                }
            }

            if (bestIndex < 0 || bestDistance > distanceThreshold)
            {
                clusters.Add(new SpeakerCluster(track.Embedding));
                track.ClusterIndex = clusters.Count - 1;
            }
            else
            {
                clusters[bestIndex].Add(track.Embedding);
                track.ClusterIndex = bestIndex;
            }
        }
        return clusters;
    }

    private static IReadOnlyList<SpeakerTurn> BuildTurns(
        IReadOnlyList<EmbeddedTrack> tracks,
        IReadOnlyList<SpeechInterval> speechIntervals)
    {
        var raw = tracks
            .SelectMany(track => track.Segments.Select(segment => (track.ClusterIndex, segment)))
            .GroupBy(value => value.ClusterIndex)
            .SelectMany(group => MergeSegments(group.Select(value => value.segment), group.Key))
            .Where(turn => OverlapsSpeech(turn.StartSeconds, turn.EndSeconds, speechIntervals))
            .OrderBy(turn => turn.StartSeconds)
            .ThenBy(turn => turn.Speaker, StringComparer.Ordinal)
            .ToList();

        for (var index = 0; index < raw.Count; index++)
        {
            var hasOverlap = raw.Any(other =>
                other.Speaker != raw[index].Speaker &&
                Math.Min(other.EndSeconds, raw[index].EndSeconds) - Math.Max(other.StartSeconds, raw[index].StartSeconds) > OverlapSeconds);
            raw[index] = raw[index] with { Id = $"turn-{index:D4}", Overlap = hasOverlap };
        }
        return raw;
    }

    private static IEnumerable<SpeakerTurn> MergeSegments(IEnumerable<TrackSegment> segments, int clusterIndex)
    {
        var ordered = segments.OrderBy(segment => segment.StartSeconds).ToArray();
        if (ordered.Length == 0)
            yield break;

        var start = ordered[0].StartSeconds;
        var end = ordered[0].EndSeconds;
        for (var index = 1; index < ordered.Length; index++)
        {
            if (ordered[index].StartSeconds <= end + MergeGapSeconds)
            {
                end = Math.Max(end, ordered[index].EndSeconds);
                continue;
            }

            yield return CreateTurn(clusterIndex, start, end);
            start = ordered[index].StartSeconds;
            end = ordered[index].EndSeconds;
        }
        yield return CreateTurn(clusterIndex, start, end);
    }

    private static SpeakerTurn CreateTurn(int clusterIndex, double start, double end) => new()
    {
        Id = string.Empty,
        StartSeconds = start,
        EndSeconds = end,
        Speaker = $"speaker-{clusterIndex + 1}",
    };

    private static async Task<WorkerResult<IReadOnlyList<SpeakerTurn>>> WriteResultAsync(
        DiarizationArguments arguments,
        IReadOnlyList<SpeakerTurn> turns,
        CancellationToken cancellationToken)
    {
        var outputPath = Path.GetFullPath(arguments.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await using var stream = File.Create(outputPath);
        await JsonSerializer.SerializeAsync(stream, turns, JsonOptions, cancellationToken).ConfigureAwait(false);
        return WorkerResult<IReadOnlyList<SpeakerTurn>>.Completed(
            turns,
            $"Community-1 ONNX diarization produced {turns.Count} speaker turn(s).");
    }

    private static void ValidateSpeakerCount(IReadOnlyList<SpeakerTurn> turns, DiarizationArguments arguments)
    {
        var count = turns.Select(turn => turn.Speaker).Distinct(StringComparer.Ordinal).Count();
        if (arguments.ExpectedSpeakerCount is not null && count != arguments.ExpectedSpeakerCount)
            throw new InvalidDataException($"The diarization result contains {count} speakers; expected {arguments.ExpectedSpeakerCount}.");
        if (arguments.MinimumSpeakerCount is not null && count < arguments.MinimumSpeakerCount)
            throw new InvalidDataException($"The diarization result contains {count} speakers; minimum is {arguments.MinimumSpeakerCount}.");
        if (arguments.MaximumSpeakerCount is not null && count > arguments.MaximumSpeakerCount)
            throw new InvalidDataException($"The diarization result contains {count} speakers; maximum is {arguments.MaximumSpeakerCount}.");
    }

    private static bool OverlapsSpeech(double start, double end, IReadOnlyList<SpeechInterval> intervals) =>
        intervals.Any(interval => Math.Min(end, interval.EndSeconds) - Math.Max(start, interval.StartSeconds) > 0.01);

    private static int ArgMax(float[] values, int offset, int length)
    {
        var best = offset;
        for (var index = offset + 1; index < offset + length; index++)
        {
            if (values[index] > values[best])
                best = index;
        }
        return best - offset;
    }

    private static void Normalize(float[] vector)
    {
        var length = Math.Sqrt(vector.Sum(value => value * value));
        if (length <= double.Epsilon)
            throw new InvalidDataException("The embedding model returned a zero vector.");
        for (var index = 0; index < vector.Length; index++)
            vector[index] /= (float)length;
    }

    private static double Dot(float[] left, float[] right)
    {
        var result = 0.0;
        for (var index = 0; index < left.Length; index++)
            result += left[index] * right[index];
        return result;
    }

    private sealed class LocalTrack
    {
        public List<TrackSegment> Segments { get; } = new();
        public List<float> SoloAudio { get; } = new();
    }

    private sealed class EmbeddedTrack(IReadOnlyList<TrackSegment> segments, float[] embedding)
    {
        public IReadOnlyList<TrackSegment> Segments { get; } = segments;
        public float[] Embedding { get; } = embedding;
        public int ClusterIndex { get; set; }
    }

    private sealed class SpeakerCluster(float[] embedding)
    {
        public float[] Centroid { get; private set; } = embedding.ToArray();
        private int Count { get; set; } = 1;

        public void Add(float[] embedding)
        {
            for (var index = 0; index < Centroid.Length; index++)
                Centroid[index] = (Centroid[index] * Count + embedding[index]) / (Count + 1);
            Count++;
            Normalize(Centroid);
        }
    }

    private sealed record TrackSegment(double StartSeconds, double EndSeconds);
}
