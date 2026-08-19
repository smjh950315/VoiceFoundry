using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Stores completed audio-extraction results for reruns and downstream stages.</summary>
public interface IAudioExtractionCatalog
{
    /// <summary>Gets one extraction result by its pipeline run identifier.</summary>
    Task<AudioExtractionRecord?> GetAsync(
        string runId,
        CancellationToken cancellationToken = default);

    /// <summary>Gets the most recent extraction result for a source.</summary>
    Task<AudioExtractionRecord?> GetLatestBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default);

    /// <summary>Creates or updates an extraction result.</summary>
    Task UpsertAsync(
        AudioExtractionRecord extraction,
        CancellationToken cancellationToken = default);
}
