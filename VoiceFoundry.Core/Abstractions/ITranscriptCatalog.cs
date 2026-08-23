using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Stores completed transcription results for downstream quality and export stages.</summary>
public interface ITranscriptCatalog
{
    /// <summary>Gets one transcription result by pipeline run identifier.</summary>
    Task<TranscriptionRecord?> GetAsync(string runId, CancellationToken cancellationToken = default);

    /// <summary>Gets the most recent transcription result for a source.</summary>
    Task<TranscriptionRecord?> GetLatestBySourceAsync(string sourceId, CancellationToken cancellationToken = default);

    /// <summary>Creates or updates a transcription result.</summary>
    Task UpsertAsync(TranscriptionRecord transcription, CancellationToken cancellationToken = default);
}
