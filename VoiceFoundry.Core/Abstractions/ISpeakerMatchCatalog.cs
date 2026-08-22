using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Stores completed speaker-identification results for downstream matching and reruns.</summary>
public interface ISpeakerMatchCatalog
{
    /// <summary>Gets one identification result by its pipeline run identifier.</summary>
    Task<SpeakerIdentificationRecord?> GetAsync(
        string runId,
        CancellationToken cancellationToken = default);

    /// <summary>Gets the most recent identification result for a source.</summary>
    Task<SpeakerIdentificationRecord?> GetLatestBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default);

    /// <summary>Creates or updates an identification result.</summary>
    Task UpsertAsync(
        SpeakerIdentificationRecord identification,
        CancellationToken cancellationToken = default);
}
