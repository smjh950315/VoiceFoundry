using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Stores completed VAD results for downstream processing and reruns.</summary>
public interface ISpeechIntervalCatalog
{
    /// <summary>Gets one VAD result by its pipeline run identifier.</summary>
    Task<SpeechDetectionRecord?> GetAsync(
        string runId,
        CancellationToken cancellationToken = default);

    /// <summary>Gets the most recent VAD result for a source.</summary>
    Task<SpeechDetectionRecord?> GetLatestBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default);

    /// <summary>Creates or updates a VAD result.</summary>
    Task UpsertAsync(
        SpeechDetectionRecord detection,
        CancellationToken cancellationToken = default);
}
