using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Stores completed source-separation results for downstream stages and reruns.</summary>
public interface IAudioSeparationCatalog
{
    /// <summary>Gets one separation result by its pipeline run identifier.</summary>
    Task<AudioSeparationRecord?> GetAsync(
        string runId,
        CancellationToken cancellationToken = default);

    /// <summary>Gets the most recent separation result for a source and target.</summary>
    Task<AudioSeparationRecord?> GetLatestBySourceAsync(
        string sourceId,
        string target,
        CancellationToken cancellationToken = default);

    /// <summary>Creates or updates a separation result.</summary>
    Task UpsertAsync(
        AudioSeparationRecord separation,
        CancellationToken cancellationToken = default);
}
