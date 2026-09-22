using System.Security.Cryptography;
using System.Text.Json;

namespace VoiceFoundry.Processing.Diarization.CommunityOnnx;

/// <summary>
/// Explicit, direct-App-only diagnostics for capturing and replaying Community-1 embeddings.
/// These paths are never inferred from model locations and are not part of Web job snapshots.
/// </summary>
public sealed record CommunityOnnxDiagnosticOptions
{
    public string? WriteEmbeddingCachePath { get; init; }
    public string? ReplayEmbeddingCachePath { get; init; }
    public string? ClusterAssignmentsPath { get; init; }
}

internal sealed record CommunityOnnxEmbeddingCache
{
    public const int CurrentSchemaVersion = 1;
    public const string CurrentAlgorithm = "community1-onnx-masked-features-kaldi-v1";

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string Algorithm { get; init; } = CurrentAlgorithm;
    public required string AudioSha256 { get; init; }
    public required string SegmentationModelSha256 { get; init; }
    public required string EmbeddingModelSha256 { get; init; }
    public required double AudioDurationSeconds { get; init; }
    public required IReadOnlyList<byte[]> ActiveSpeakerCountsByWindow { get; init; }
    public required IReadOnlyList<CommunityOnnxCachedTrack> Tracks { get; init; }

    public static async Task<CommunityOnnxEmbeddingCache> LoadAsync(
        string path,
        string sourceAudioPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException("The Community-1 embedding cache was not found.", path);

        await using var stream = File.OpenRead(path);
        var cache = await JsonSerializer.DeserializeAsync<CommunityOnnxEmbeddingCache>(
            stream,
            CommunityOnnxDiagnosticJson.Options,
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The Community-1 embedding cache is empty.");
        cache.Validate();

        var audioHash = await HashFileAsync(sourceAudioPath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(cache.AudioSha256, audioHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Community-1 embedding cache does not match the supplied audio artifact.");
        return cache;
    }

    public async Task WriteAsync(string path, CancellationToken cancellationToken)
    {
        Validate();
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1024 * 1024,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    this,
                    CommunityOnnxDiagnosticJson.Options,
                    cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            File.Move(temporaryPath, fullPath, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion || Algorithm != CurrentAlgorithm)
            throw new InvalidDataException("The Community-1 embedding cache has an unsupported schema or algorithm identifier.");
        if (!double.IsFinite(AudioDurationSeconds) || AudioDurationSeconds <= 0)
            throw new InvalidDataException("The Community-1 embedding cache has an invalid audio duration.");
        ValidateSha256(AudioSha256, nameof(AudioSha256));
        ValidateSha256(SegmentationModelSha256, nameof(SegmentationModelSha256));
        ValidateSha256(EmbeddingModelSha256, nameof(EmbeddingModelSha256));
        if (ActiveSpeakerCountsByWindow is null ||
            ActiveSpeakerCountsByWindow.Count == 0 ||
            ActiveSpeakerCountsByWindow.Any(window => window is null || window.Length == 0))
            throw new InvalidDataException("The Community-1 embedding cache must contain detection frames.");
        if (Tracks is null)
            throw new InvalidDataException("The Community-1 embedding cache must contain a track collection.");
        foreach (var track in Tracks)
        {
            if (track is null)
                throw new InvalidDataException("The Community-1 embedding cache contains a null track.");
            track.Validate(ActiveSpeakerCountsByWindow);
        }
    }

    public static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1024 * 1024];
        int count;
        while ((count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            hash.AppendData(buffer, 0, count);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static void ValidateSha256(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length != 64 ||
            value.Any(character => !Uri.IsHexDigit(character)))
            throw new InvalidDataException($"The Community-1 embedding cache field '{name}' is not a SHA-256 digest.");
    }
}

internal sealed record CommunityOnnxCachedTrack
{
    public required int WindowIndex { get; init; }
    public required IReadOnlyList<int> SegmentFrameIndices { get; init; }
    public required float[] Embedding { get; init; }

    public void Validate(IReadOnlyList<byte[]> activeSpeakerCountsByWindow)
    {
        if (WindowIndex < 0 || WindowIndex >= activeSpeakerCountsByWindow.Count)
            throw new InvalidDataException("A cached Community-1 track has an invalid window index.");
        if (SegmentFrameIndices is null ||
            SegmentFrameIndices.Count == 0 ||
            SegmentFrameIndices.Any(frame => frame < 0 || frame >= activeSpeakerCountsByWindow[WindowIndex].Length))
        {
            throw new InvalidDataException("A cached Community-1 track has an invalid segmentation frame index.");
        }
        if (Embedding is null ||
            Embedding.Length != 256 ||
            Embedding.Any(value => !float.IsFinite(value)) ||
            Embedding.Sum(value => (double)value * value) <= 0)
            throw new InvalidDataException("A cached Community-1 track must contain 256 finite embedding values.");
    }
}

internal sealed record CommunityOnnxClusterAssignments
{
    public int SchemaVersion { get; init; }
    public required string SourceCacheSha256 { get; init; }
    public required IReadOnlyList<int> Assignments { get; init; }

    public static async Task<CommunityOnnxClusterAssignments> LoadAsync(
        string path,
        string cachePath,
        int expectedCount,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new FileNotFoundException("The Community-1 cluster-assignment file was not found.", path);

        await using var stream = File.OpenRead(path);
        var value = await JsonSerializer.DeserializeAsync<CommunityOnnxClusterAssignments>(
            stream,
            CommunityOnnxDiagnosticJson.Options,
            cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The Community-1 cluster-assignment file is empty.");
        if (value.SchemaVersion != 1 || value.Assignments is null || value.Assignments.Count != expectedCount ||
            value.Assignments.Any(assignment => assignment < 0))
        {
            throw new InvalidDataException("The Community-1 cluster-assignment file has an invalid schema or assignment count.");
        }

        var cacheHash = await CommunityOnnxEmbeddingCache.HashFileAsync(cachePath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(value.SourceCacheSha256, cacheHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Community-1 cluster assignments do not belong to the selected embedding cache.");
        return value;
    }
}

internal static class CommunityOnnxDiagnosticJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };
}
