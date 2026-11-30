using System.Text.Json;
using VoiceFoundry.OrtAdapter;
using VoiceFoundry.OrtAdapter.Implementation.Cyh;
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
    private const int SegmentationStride = 16_000;
    private const int SegmentationFrames = 589;
    private const int PowersetClasses = 7;
    private const int EmbeddingFeatureFrames = 998;
    private const int EmbeddingSize = 256;
    private const int MinimumEmbeddingSamples = SampleRate * 2;
    private const double MergeGapSeconds = 0.001;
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
    private readonly CommunityOnnxDiagnosticOptions _diagnostics;

    public CommunityOnnxDiarizationWorker()
        : this(CyhOrtSessionFactory.ForPolicy(OnnxSessionPolicy.CpuOnly), null)
    {
    }

    public CommunityOnnxDiarizationWorker(IOnnxSessionFactory sessionFactory)
        : this(sessionFactory, null)
    {
    }

    public CommunityOnnxDiarizationWorker(
        IOnnxSessionFactory sessionFactory,
        CommunityOnnxDiagnosticOptions? diagnostics)
    {
        _sessionFactory = sessionFactory ?? throw new ArgumentNullException(nameof(sessionFactory));
        _diagnostics = diagnostics ?? new CommunityOnnxDiagnosticOptions();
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
            DetectionResult detection;
            IReadOnlyList<EmbeddedTrack> embeddedTracks;
            double audioDuration;
            if (!string.IsNullOrWhiteSpace(_diagnostics.ReplayEmbeddingCachePath))
            {
                var cache = await CommunityOnnxEmbeddingCache.LoadAsync(
                    _diagnostics.ReplayEmbeddingCachePath,
                    arguments.InputAudio.Path,
                    cancellationToken).ConfigureAwait(false);
                (detection, embeddedTracks) = RestoreCache(cache);
                audioDuration = cache.AudioDurationSeconds;
            }
            else
            {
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

                // Community-1 segmentation is the M4 speech-activity authority. Upstream
                // VAD remains a persisted M2 artifact, but using it as a hard gate here
                // irreversibly removes speech that the diarization model can detect.
                detection = DetectTracks(segmentation, samples, cancellationToken);
                embeddedTracks = EmbedTracks(embedding, detection.Tracks, samples, cancellationToken);
                audioDuration = samples.Length / (double)SampleRate;
                if (!string.IsNullOrWhiteSpace(_diagnostics.WriteEmbeddingCachePath))
                {
                    var cache = await CreateCacheAsync(
                        arguments,
                        detection,
                        embeddedTracks,
                        audioDuration,
                        cancellationToken).ConfigureAwait(false);
                    await cache.WriteAsync(_diagnostics.WriteEmbeddingCachePath, cancellationToken).ConfigureAwait(false);
                }
            }

            if (!string.IsNullOrWhiteSpace(_diagnostics.ClusterAssignmentsPath))
            {
                if (string.IsNullOrWhiteSpace(_diagnostics.ReplayEmbeddingCachePath))
                    throw new InvalidOperationException("External cluster assignments require ReplayEmbeddingCachePath.");
                var assignments = await CommunityOnnxClusterAssignments.LoadAsync(
                    _diagnostics.ClusterAssignmentsPath,
                    _diagnostics.ReplayEmbeddingCachePath,
                    embeddedTracks.Count,
                    cancellationToken).ConfigureAwait(false);
                for (var index = 0; index < embeddedTracks.Count; index++)
                    embeddedTracks[index].ClusterIndex = assignments.Assignments[index];
            }
            else
            {
                Cluster(embeddedTracks, arguments.EmbeddingDistanceThreshold);
            }
            var turns = BuildTurns(
                embeddedTracks,
                detection.Frames,
                audioDuration);
            return await WriteResultAsync(
                arguments,
                turns,
                AssessSpeakerCount(turns, arguments),
                cancellationToken).ConfigureAwait(false);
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

    internal static void ValidateSegmentationModel(IOrtSession session)
    {
        if (session.Inputs.Count != 1)
            throw new InvalidDataException($"The Community-1 segmentation model must have exactly one input; found {session.Inputs.Count}.");

        var input = session.Inputs[0];
        if (input.ElementType != typeof(float) || input.Shape.Count != 3)
            throw new InvalidDataException("The Community-1 segmentation input must be a float32 rank-three tensor.");

        var output = session.Outputs.FirstOrDefault(value => value.Shape.Count == 3 && value.Shape[^1] == PowersetClasses);
        if (output is null || output.ElementType != typeof(float))
            throw new InvalidDataException("The Community-1 segmentation output must be a float32 [batch,frames,7] tensor.");
    }

    internal static void ValidateEmbeddingModel(IOrtSession session)
    {
        if (session.Inputs.Count != 1)
            throw new InvalidDataException($"The Community-1 embedding model must have exactly one input; found {session.Inputs.Count}.");

        var input = session.Inputs[0];
        if (input.ElementType != typeof(float) || input.Shape.Count != 3 || input.Shape[^1] != 80)
            throw new InvalidDataException("The Community-1 embedding input must be a float32 [batch,frames,80] tensor.");

        var output = session.Outputs.FirstOrDefault(value => value.Shape.Count == 2 && value.Shape[^1] == EmbeddingSize);
        if (output is null || output.ElementType != typeof(float))
            throw new InvalidDataException("The Community-1 embedding output must be a float32 [batch,256] tensor.");
    }

    private static float[] Load16KMono(string path)
    {
        var samples = WaveAudioReader.ReadMono(path, out var sampleRate);
        var resampled = WaveAudioReader.ResampleSincHann(samples, sampleRate, SampleRate);
        var sourceDuration = samples.LongLength / (double)sampleRate;
        var resampledDuration = resampled.LongLength / (double)SampleRate;
        if (Math.Abs(sourceDuration - resampledDuration) > 1.0 / SampleRate)
        {
            throw new InvalidDataException(
                $"The 16 kHz diarization waveform duration ({resampledDuration:F3}s) does not match the source duration ({sourceDuration:F3}s).");
        }

        return resampled;
    }

    private static DetectionResult DetectTracks(
        IOrtSession session,
        float[] samples,
        CancellationToken cancellationToken)
    {
        var tracks = new List<LocalTrack>();
        var detectedFrames = new List<DetectedFrame>();
        // Cover the audio with full 10-second windows plus at most one padded tail window.
        // Counting from the stride alone would add nine increasingly empty windows at EOF.
        var windowCount = samples.Length <= SegmentationSamples
            ? 1
            : 1 + (int)Math.Ceiling((samples.Length - SegmentationSamples) / (double)SegmentationStride);
        var input = new float[SegmentationSamples];
        var inputShape = new long[] { 1, 1, SegmentationSamples };

        for (var windowIndex = 0; windowIndex < windowCount; windowIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = windowIndex * SegmentationStride;
            Array.Clear(input);
            Array.Copy(samples, start, input, 0, Math.Min(SegmentationSamples, samples.Length - start));
            var result = session.RunFirstOutput([new OrtTensor(input, inputShape)]).GetData<float>();
            var output = session.Outputs.First(value => value.Shape.Count == 3 && value.Shape[^1] == PowersetClasses);
            var frames = output.Shape[1] > 0 ? checked((int)output.Shape[1]) : SegmentationFrames;
            if (result.Length != frames * PowersetClasses)
                throw new InvalidDataException("The segmentation output has an unexpected element count.");

            var windowTracks = Enumerable.Range(0, 3)
                .Select(_ => new LocalTrack(windowIndex, frames))
                .ToArray();
            for (var frame = 0; frame < frames; frame++)
            {
                var classIndex = ArgMax(result, frame * PowersetClasses, PowersetClasses);
                var activeSpeakers = PowersetSpeakers[classIndex];
                var frameStart = start / (double)SampleRate + frame * (SegmentationSamples / (double)SampleRate) / frames;
                var frameEnd = start / (double)SampleRate + (frame + 1) * (SegmentationSamples / (double)SampleRate) / frames;
                detectedFrames.Add(new DetectedFrame(windowIndex, frame, activeSpeakers.Length));
                if (activeSpeakers.Length == 0)
                    continue;

                foreach (var localSpeaker in activeSpeakers)
                {
                    var track = windowTracks[localSpeaker];
                    track.Segments.Add(new TrackSegment(frame, frameStart, frameEnd));
                    if (activeSpeakers.Length == 1)
                        track.CleanActivity[frame] = true;
                }
            }

            foreach (var track in windowTracks)
            {
                var cleanSamples = track.CleanActivity.Count(active => active) * SegmentationSamples / frames;
                if (cleanSamples >= MinimumEmbeddingSamples && track.Segments.Count > 0)
                    tracks.Add(track);
            }
        }

        return new DetectionResult(tracks, detectedFrames);
    }

    private static IReadOnlyList<EmbeddedTrack> EmbedTracks(
        IOrtSession session,
        IReadOnlyList<LocalTrack> tracks,
        float[] samples,
        CancellationToken cancellationToken)
    {
        var embedded = new List<EmbeddedTrack>(tracks.Count);
        var cachedWindowIndex = -1;
        float[]? windowFeatures = null;
        foreach (var track in tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (windowFeatures is null || cachedWindowIndex != track.WindowIndex)
            {
                var window = new float[SegmentationSamples];
                var start = track.WindowIndex * SegmentationStride;
                Array.Copy(samples, start, window, 0, Math.Min(window.Length, samples.Length - start));
                windowFeatures = KaldiFilterBank.Compute(window, EmbeddingFeatureFrames);
                cachedWindowIndex = track.WindowIndex;
            }

            var features = SelectMaskedFeatureFrames(
                windowFeatures,
                EmbeddingFeatureFrames,
                track.CleanActivity);
            var inputShape = new long[] { 1, features.Length / 80, 80 };
            var result = session.RunFirstOutput([new OrtTensor(features, inputShape)]).GetData<float>();
            if (result.Length < EmbeddingSize)
                throw new InvalidDataException("The embedding output has fewer than 256 values.");

            var vector = result[..EmbeddingSize].ToArray();
            Normalize(vector);
            embedded.Add(new EmbeddedTrack(track.WindowIndex, track.Segments, vector));
        }
        return embedded;
    }

    private static async Task<CommunityOnnxEmbeddingCache> CreateCacheAsync(
        DiarizationArguments arguments,
        DetectionResult detection,
        IReadOnlyList<EmbeddedTrack> embeddedTracks,
        double audioDuration,
        CancellationToken cancellationToken)
    {
        var hashTasks = new[]
        {
            CommunityOnnxEmbeddingCache.HashFileAsync(arguments.InputAudio.Path, cancellationToken),
            CommunityOnnxEmbeddingCache.HashFileAsync(arguments.SegmentationModelPath!, cancellationToken),
            CommunityOnnxEmbeddingCache.HashFileAsync(arguments.EmbeddingModelPath!, cancellationToken),
        };
        await Task.WhenAll(hashTasks).ConfigureAwait(false);

        var windowCount = detection.Frames.Count == 0 ? 0 : detection.Frames.Max(frame => frame.WindowIndex) + 1;
        var countsByWindow = new byte[windowCount][];
        foreach (var window in detection.Frames.GroupBy(frame => frame.WindowIndex))
        {
            var frameCount = window.Max(frame => frame.FrameIndex) + 1;
            var counts = new byte[frameCount];
            foreach (var frame in window)
                counts[frame.FrameIndex] = checked((byte)frame.ActiveSpeakerCount);
            countsByWindow[window.Key] = counts;
        }

        return new CommunityOnnxEmbeddingCache
        {
            AudioSha256 = hashTasks[0].Result,
            SegmentationModelSha256 = hashTasks[1].Result,
            EmbeddingModelSha256 = hashTasks[2].Result,
            AudioDurationSeconds = audioDuration,
            ActiveSpeakerCountsByWindow = countsByWindow,
            Tracks = embeddedTracks.Select(track => new CommunityOnnxCachedTrack
            {
                WindowIndex = track.WindowIndex,
                SegmentFrameIndices = track.Segments.Select(segment => segment.FrameIndex).ToArray(),
                Embedding = track.Embedding.ToArray(),
            }).ToArray(),
        };
    }

    private static (DetectionResult Detection, IReadOnlyList<EmbeddedTrack> Tracks) RestoreCache(
        CommunityOnnxEmbeddingCache cache)
    {
        var frames = cache.ActiveSpeakerCountsByWindow
            .SelectMany((window, windowIndex) => window.Select((count, frameIndex) =>
                new DetectedFrame(windowIndex, frameIndex, count)))
            .ToArray();
        var tracks = cache.Tracks.Select(track =>
        {
            var frameDuration = SegmentationSamples / (double)SampleRate /
                cache.ActiveSpeakerCountsByWindow[track.WindowIndex].Length;
            var windowStart = track.WindowIndex * SegmentationStride / (double)SampleRate;
            var segments = track.SegmentFrameIndices.Select(frame => new TrackSegment(
                frame,
                windowStart + frame * frameDuration,
                windowStart + (frame + 1) * frameDuration)).ToArray();
            return new EmbeddedTrack(track.WindowIndex, segments, track.Embedding.ToArray());
        }).ToArray();
        return (new DetectionResult(Array.Empty<LocalTrack>(), frames), tracks);
    }

    internal static float[] SelectMaskedFeatureFrames(
        float[] features,
        int featureFrameCount,
        IReadOnlyList<bool> activity)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(activity);
        if (featureFrameCount <= 0 || features.Length != featureFrameCount * 80)
            throw new ArgumentException("Feature data must contain exactly 80 values per frame.", nameof(features));
        if (activity.Count == 0)
            throw new ArgumentException("At least one activity frame is required.", nameof(activity));

        var selectedFrameCount = Enumerable.Range(0, featureFrameCount)
            .Count(frame => activity[Math.Min(activity.Count - 1, frame * activity.Count / featureFrameCount)]);
        if (selectedFrameCount == 0)
            throw new InvalidDataException("The speaker mask did not select any embedding feature frames.");

        var selected = new float[selectedFrameCount * 80];
        var destination = 0;
        for (var frame = 0; frame < featureFrameCount; frame++)
        {
            var activityFrame = Math.Min(activity.Count - 1, frame * activity.Count / featureFrameCount);
            if (!activity[activityFrame])
                continue;

            Array.Copy(features, frame * 80, selected, destination, 80);
            destination += 80;
        }
        return selected;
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
        RefineClusters(tracks, clusters);
        return clusters;
    }

    private static void RefineClusters(IReadOnlyList<EmbeddedTrack> tracks, IReadOnlyList<SpeakerCluster> clusters)
    {
        if (tracks.Count == 0 || clusters.Count < 2)
            return;

        var centroids = clusters.Select(cluster => cluster.Centroid.ToArray()).ToArray();
        var previousAssignments = tracks.Select(track => track.ClusterIndex).ToArray();
        for (var iteration = 0; iteration < 20; iteration++)
        {
            var changed = false;
            var assignments = new int[tracks.Count];
            var counts = new int[centroids.Length];
            for (var trackIndex = 0; trackIndex < tracks.Count; trackIndex++)
            {
                var track = tracks[trackIndex];
                var bestCluster = 0;
                var bestSimilarity = double.NegativeInfinity;
                for (var clusterIndex = 0; clusterIndex < centroids.Length; clusterIndex++)
                {
                    var similarity = Dot(track.Embedding, centroids[clusterIndex]);
                    if (similarity > bestSimilarity)
                    {
                        bestSimilarity = similarity;
                        bestCluster = clusterIndex;
                    }
                }

                assignments[trackIndex] = bestCluster;
                counts[bestCluster]++;
                changed |= bestCluster != previousAssignments[trackIndex];
            }

            if (counts.Any(count => count == 0))
                break;

            var sums = Enumerable.Range(0, centroids.Length)
                .Select(_ => new float[EmbeddingSize])
                .ToArray();
            var weights = new double[centroids.Length];
            for (var trackIndex = 0; trackIndex < tracks.Count; trackIndex++)
            {
                var clusterIndex = assignments[trackIndex];
                var track = tracks[trackIndex];
                var weight = Math.Max(1, track.Segments.Count);
                weights[clusterIndex] += weight;
                for (var valueIndex = 0; valueIndex < EmbeddingSize; valueIndex++)
                    sums[clusterIndex][valueIndex] += track.Embedding[valueIndex] * weight;
            }

            for (var clusterIndex = 0; clusterIndex < centroids.Length; clusterIndex++)
            {
                for (var valueIndex = 0; valueIndex < EmbeddingSize; valueIndex++)
                    sums[clusterIndex][valueIndex] /= (float)weights[clusterIndex];
                Normalize(sums[clusterIndex]);
                centroids[clusterIndex] = sums[clusterIndex];
            }

            for (var trackIndex = 0; trackIndex < tracks.Count; trackIndex++)
            {
                tracks[trackIndex].ClusterIndex = assignments[trackIndex];
                previousAssignments[trackIndex] = assignments[trackIndex];
            }
            if (!changed)
                break;
        }
    }

    private static IReadOnlyList<SpeakerTurn> BuildTurns(
        IReadOnlyList<EmbeddedTrack> tracks,
        IReadOnlyList<DetectedFrame> detectedFrames,
        double audioDuration)
    {
        if (tracks.Count == 0 || detectedFrames.Count == 0)
            return Array.Empty<SpeakerTurn>();

        var frameDuration = SegmentationSamples / (double)SampleRate / SegmentationFrames;
        var globalFrameCount = Math.Max(1, (int)Math.Ceiling(audioDuration / frameDuration));
        var clusterCount = tracks.Max(track => track.ClusterIndex) + 1;
        // Reconstruct one global timeline from the overlapping segmentation windows. This
        // prevents the same physical speaker from being emitted once per local window.
        var speakerCountSum = new int[globalFrameCount];
        var speakerCountContributions = new int[globalFrameCount];
        foreach (var frame in detectedFrames)
        {
            var globalFrame = ToGlobalFrame(frame.WindowIndex, frame.FrameIndex, frameDuration, globalFrameCount);
            speakerCountSum[globalFrame] += frame.ActiveSpeakerCount;
            speakerCountContributions[globalFrame]++;
        }

        var activations = new int[clusterCount, globalFrameCount];
        var contributed = new HashSet<(int WindowIndex, int FrameIndex, int ClusterIndex)>();
        foreach (var track in tracks)
        {
            foreach (var segment in track.Segments)
            {
                if (!contributed.Add((track.WindowIndex, segment.FrameIndex, track.ClusterIndex)))
                    continue;
                var globalFrame = ToGlobalFrame(track.WindowIndex, segment.FrameIndex, frameDuration, globalFrameCount);
                activations[track.ClusterIndex, globalFrame]++;
            }
        }

        var reconstructed = Enumerable.Range(0, clusterCount)
            .ToDictionary(cluster => cluster, _ => new List<TrackSegment>());
        for (var frame = 0; frame < globalFrameCount; frame++)
        {
            if (speakerCountContributions[frame] == 0)
                continue;

            var speakerCount = (int)Math.Round(
                speakerCountSum[frame] / (double)speakerCountContributions[frame],
                MidpointRounding.ToEven);
            if (speakerCount <= 0)
                continue;

            var selected = Enumerable.Range(0, clusterCount)
                .Where(cluster => activations[cluster, frame] > 0)
                .OrderByDescending(cluster => activations[cluster, frame])
                .ThenBy(cluster => cluster)
                .Take(speakerCount);
            var start = frame * frameDuration;
            var end = Math.Min(audioDuration, start + frameDuration);
            foreach (var cluster in selected)
                reconstructed[cluster].Add(new TrackSegment(frame, start, end));
        }

        var raw = reconstructed
            .SelectMany(pair => MergeSegments(pair.Value, pair.Key))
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

    private static int ToGlobalFrame(int windowIndex, int localFrame, double frameDuration, int frameCount) =>
        Math.Clamp(
            (int)Math.Round(
                windowIndex * SegmentationStride / (double)SampleRate / frameDuration,
                MidpointRounding.ToEven) + localFrame,
            0,
            frameCount - 1);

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
        IReadOnlyList<WorkerDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        var outputPath = Path.GetFullPath(arguments.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await using var stream = File.Create(outputPath);
        await JsonSerializer.SerializeAsync(stream, turns, JsonOptions, cancellationToken).ConfigureAwait(false);
        var speakerCount = turns.Select(turn => turn.Speaker).Distinct(StringComparer.Ordinal).Count();
        var message = $"Community-1 ONNX diarization produced {turns.Count} speaker turn(s) across {speakerCount} speaker(s).";
        if (diagnostics.Count > 0)
            message += " The configured speaker-count expectation was not met; review is recommended.";

        return new WorkerResult<IReadOnlyList<SpeakerTurn>>
        {
            Status = WorkerStatus.Completed,
            Output = turns,
            Message = message,
            Diagnostics = diagnostics,
        };
    }

    internal static IReadOnlyList<WorkerDiagnostic> AssessSpeakerCount(
        IReadOnlyList<SpeakerTurn> turns,
        DiarizationArguments arguments)
    {
        var count = turns.Select(turn => turn.Speaker).Distinct(StringComparer.Ordinal).Count();
        var mismatches = new List<string>();
        if (arguments.ExpectedSpeakerCount is { } expected && count != expected)
            mismatches.Add($"expected {expected}");
        if (arguments.MinimumSpeakerCount is { } minimum && count < minimum)
            mismatches.Add($"minimum {minimum}");
        if (arguments.MaximumSpeakerCount is { } maximum && count > maximum)
            mismatches.Add($"maximum {maximum}");

        if (mismatches.Count == 0)
            return Array.Empty<WorkerDiagnostic>();

        return new[]
        {
            new WorkerDiagnostic
            {
                Code = "speaker_count_outside_expectation",
                IsError = false,
                Message = $"Detected {count} speaker(s); configured expectation: {string.Join(", ", mismatches)}. Processing continued with the detected result.",
            },
        };
    }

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

    private sealed class LocalTrack(int windowIndex, int frameCount)
    {
        public int WindowIndex { get; } = windowIndex;
        public List<TrackSegment> Segments { get; } = new();
        public bool[] CleanActivity { get; } = new bool[frameCount];
    }

    private sealed class EmbeddedTrack(
        int windowIndex,
        IReadOnlyList<TrackSegment> segments,
        float[] embedding)
    {
        public int WindowIndex { get; } = windowIndex;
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

    private sealed record DetectionResult(
        IReadOnlyList<LocalTrack> Tracks,
        IReadOnlyList<DetectedFrame> Frames);

    private sealed record DetectedFrame(
        int WindowIndex,
        int FrameIndex,
        int ActiveSpeakerCount);

    private sealed record TrackSegment(
        int FrameIndex,
        double StartSeconds,
        double EndSeconds);
}
