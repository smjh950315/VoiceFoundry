using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Stores completed diarization results for downstream processing and reruns.</summary>
public interface ISpeakerTurnCatalog
{
    /// <summary>Gets one diarization result by its pipeline run identifier.</summary>
    Task<SpeakerDiarizationRecord?> GetAsync(
        string runId,
        CancellationToken cancellationToken = default);

    /// <summary>Gets the most recent diarization result for a source.</summary>
    Task<SpeakerDiarizationRecord?> GetLatestBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default);

    /// <summary>Creates or updates a diarization result.</summary>
    Task UpsertAsync(
        SpeakerDiarizationRecord diarization,
        CancellationToken cancellationToken = default);
}
