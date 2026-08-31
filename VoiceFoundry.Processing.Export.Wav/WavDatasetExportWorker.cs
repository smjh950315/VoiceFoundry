using System.Security.Cryptography;
using System.Text.Json;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Processing.Shared.Audio;

namespace VoiceFoundry.Processing.Export.Wav;

/// <summary>Creates an idempotent WAV dataset package from explicitly selected, fully gated segments.</summary>
public sealed class WavDatasetExportWorker : IExportWorker
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public string Name => "wav.dataset";
    public PipelineStage Stage => PipelineStage.Export;

    public async Task<WorkerResult<ExportedDataset>> RunAsync(ExportArguments arguments, CancellationToken cancellationToken = default)
    {
        try
        {
            ValidateArguments(arguments);
            var ordered = arguments.Segments.OrderBy(segment => segment.SourceId, StringComparer.Ordinal)
                .ThenBy(segment => segment.StartSeconds).ThenBy(segment => segment.Id, StringComparer.Ordinal).ToArray();
            var inputHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in ordered.Select(segment => segment.AudioPath!).Distinct(StringComparer.OrdinalIgnoreCase))
                inputHashes[path] = await HashFileAsync(path, cancellationToken).ConfigureAwait(false);

            var identityBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schemaVersion = 1,
                audioFormat = "wav",
                segments = ordered.Select(segment => new
                {
                    segment.SourceId,
                    segment.Id,
                    segment.StartSeconds,
                    segment.EndSeconds,
                    segment.Text,
                    segment.TargetSpeaker,
                    segment.SpeakerMatch,
                    qualityAccepted = segment.Quality!.Accepted,
                    review = segment.Review.Status,
                    authorization = segment.Authorization.Status,
                    inputHash = inputHashes[segment.AudioPath!],
                }),
            });
            var identityHash = HashBytes(identityBytes);
            var datasetId = identityHash[..24];
            var configurationHash = HashBytes(JsonSerializer.SerializeToUtf8Bytes(new
            {
                arguments.AudioFormat,
                arguments.ExportAudio,
                arguments.RequireAuthorization,
                arguments.RequireReviewApproval,
            }));

            var outputDirectory = Path.GetFullPath(arguments.OutputDirectory);
            var manifestPath = Path.GetFullPath(arguments.DatasetManifestPath);
            if (!string.Equals(Path.GetDirectoryName(manifestPath), outputDirectory, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The dataset manifest must be directly inside the dataset output directory.");

            if (File.Exists(manifestPath))
                return WorkerResult<ExportedDataset>.Completed(await ReadExistingAsync(manifestPath, datasetId, configurationHash, identityHash, cancellationToken).ConfigureAwait(false), "Existing identical dataset reused.");
            if (Directory.Exists(outputDirectory))
                throw new InvalidOperationException($"Dataset output already exists without a reusable manifest: {outputDirectory}");

            var parent = Path.GetDirectoryName(outputDirectory)!;
            Directory.CreateDirectory(parent);
            var staging = Path.Combine(parent, $".{Path.GetFileName(outputDirectory)}.tmp.{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            try
            {
                var audioDirectory = Path.Combine(staging, "audio");
                Directory.CreateDirectory(audioDirectory);
                var entries = new List<DatasetManifestEntry>(ordered.Length);
                for (var index = 0; index < ordered.Length; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var segment = ordered[index];
                    var fileName = $"{index + 1:D6}_{Sanitize(segment.SourceId, 12)}_{Sanitize(segment.Id, 40)}.wav";
                    var stagedAudioPath = Path.Combine(audioDirectory, fileName);
                    await WaveSegmentClipper.WriteAsync(segment.AudioPath!, segment.StartSeconds, segment.EndSeconds, stagedAudioPath, 300, cancellationToken).ConfigureAwait(false);
                    entries.Add(new DatasetManifestEntry
                    {
                        SourceId = segment.SourceId,
                        SegmentId = segment.Id,
                        StartSeconds = segment.StartSeconds,
                        EndSeconds = segment.EndSeconds,
                        Text = segment.Text,
                        TargetSpeaker = segment.TargetSpeaker,
                        RelativeAudioPath = Path.Combine("audio", fileName).Replace('\\', '/'),
                        InputContentHash = inputHashes[segment.AudioPath!],
                        OutputContentHash = await HashFileAsync(stagedAudioPath, cancellationToken).ConfigureAwait(false),
                    });
                }

                var manifest = new DatasetManifest
                {
                    SchemaVersion = 1,
                    DatasetId = datasetId,
                    RunId = arguments.RunId,
                    RequestedBy = arguments.RequestedBy,
                    CreatedAt = DateTimeOffset.UtcNow,
                    ConfigurationHash = configurationHash,
                    InputContentHash = identityHash,
                    Entries = entries,
                };
                var stagedManifestPath = Path.Combine(staging, Path.GetFileName(manifestPath));
                await File.WriteAllTextAsync(stagedManifestPath, JsonSerializer.Serialize(manifest, JsonOptions), cancellationToken).ConfigureAwait(false);

                try
                {
                    Directory.Move(staging, outputDirectory);
                }
                catch (IOException) when (File.Exists(manifestPath))
                {
                    Directory.Delete(staging, recursive: true);
                    return WorkerResult<ExportedDataset>.Completed(await ReadExistingAsync(manifestPath, datasetId, configurationHash, identityHash, cancellationToken).ConfigureAwait(false), "Concurrent identical dataset reused.");
                }

                return WorkerResult<ExportedDataset>.Completed(await ReadExistingAsync(manifestPath, datasetId, configurationHash, identityHash, cancellationToken).ConfigureAwait(false));
            }
            finally
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<ExportedDataset>.Failed(exception.Message, exception.GetType().Name);
        }
    }

    private static void ValidateArguments(ExportArguments arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Segments.Count == 0)
            throw new InvalidOperationException("At least one selected segment is required for export.");
        if (!arguments.ExportAudio || !string.Equals(arguments.AudioFormat, "wav", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The WAV dataset provider requires WAV audio export.");
        if (!arguments.RequireAuthorization || !arguments.RequireReviewApproval)
            throw new InvalidOperationException("Production dataset export cannot disable authorization or review gates.");
        foreach (var segment in arguments.Segments)
        {
            var gate = SegmentGateEvaluator.Evaluate(segment);
            if (!gate.Eligible)
                throw new InvalidOperationException($"Segment '{segment.Id}' is not exportable: {gate.Message}.");
            if (!segment.Enrollment.Selected)
                throw new InvalidOperationException($"Segment '{segment.Id}' is not selected for enrollment/export.");
            if (string.IsNullOrWhiteSpace(segment.AudioPath) || !File.Exists(segment.AudioPath))
                throw new FileNotFoundException($"Segment '{segment.Id}' has no available audio artifact.", segment.AudioPath);
        }
    }

    private static async Task<ExportedDataset> ReadExistingAsync(
        string manifestPath,
        string expectedDatasetId,
        string configurationHash,
        string inputHash,
        CancellationToken cancellationToken)
    {
        var manifest = JsonSerializer.Deserialize<DatasetManifest>(await File.ReadAllTextAsync(manifestPath, cancellationToken).ConfigureAwait(false), JsonOptions)
            ?? throw new InvalidDataException("The existing dataset manifest is invalid.");
        if (!string.Equals(manifest.DatasetId, expectedDatasetId, StringComparison.Ordinal) ||
            !string.Equals(manifest.ConfigurationHash, configurationHash, StringComparison.Ordinal) ||
            !string.Equals(manifest.InputContentHash, inputHash, StringComparison.Ordinal))
            throw new InvalidOperationException("The dataset path already contains a different export request.");

        var root = Path.GetDirectoryName(manifestPath)!;
        var audioPaths = new List<string>(manifest.Entries.Count);
        foreach (var entry in manifest.Entries)
        {
            var path = Path.GetFullPath(Path.Combine(root, entry.RelativeAudioPath));
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                throw new InvalidDataException($"Dataset audio is missing: {entry.RelativeAudioPath}");
            if (!string.Equals(await HashFileAsync(path, cancellationToken).ConfigureAwait(false), entry.OutputContentHash, StringComparison.Ordinal))
                throw new InvalidDataException($"Dataset audio hash mismatch: {entry.RelativeAudioPath}");
            audioPaths.Add(path);
        }

        var manifestHash = await HashFileAsync(manifestPath, cancellationToken).ConfigureAwait(false);
        return new ExportedDataset
        {
            DatasetId = manifest.DatasetId,
            RunId = manifest.RunId,
            RequestedBy = manifest.RequestedBy,
            ManifestPath = manifestPath,
            AudioPaths = audioPaths,
            SourceIds = manifest.Entries.Select(entry => entry.SourceId).Distinct(StringComparer.Ordinal).ToArray(),
            RecordCount = manifest.Entries.Count,
            ManifestHash = manifestHash,
            CreatedAt = manifest.CreatedAt,
            Provenance = new StageProvenance
            {
                Backend = "wav.dataset",
                ConfigurationHash = manifest.ConfigurationHash,
                InputContentHash = manifest.InputContentHash,
                OutputContentHash = manifestHash,
            },
        };
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false)).ToLowerInvariant();
    }

    private static string HashBytes(byte[] value) => Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant();

    private static string Sanitize(string value, int maximumLength)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var normalized = new string(value.Select(character => invalid.Contains(character) ? '_' : character).ToArray());
        return normalized.Length <= maximumLength ? normalized : normalized[..maximumLength];
    }

    private sealed record DatasetManifest
    {
        public int SchemaVersion { get; init; }
        public required string DatasetId { get; init; }
        public required string RunId { get; init; }
        public string? RequestedBy { get; init; }
        public DateTimeOffset CreatedAt { get; init; }
        public required string ConfigurationHash { get; init; }
        public required string InputContentHash { get; init; }
        public IReadOnlyList<DatasetManifestEntry> Entries { get; init; } = Array.Empty<DatasetManifestEntry>();
    }

    private sealed record DatasetManifestEntry
    {
        public required string SourceId { get; init; }
        public required string SegmentId { get; init; }
        public double StartSeconds { get; init; }
        public double EndSeconds { get; init; }
        public required string Text { get; init; }
        public string? TargetSpeaker { get; init; }
        public required string RelativeAudioPath { get; init; }
        public required string InputContentHash { get; init; }
        public required string OutputContentHash { get; init; }
    }
}
