using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Persists Web-managed pipeline job lifecycle and result snapshots.</summary>
public interface IPipelineJobCatalog
{
    /// <summary>Gets one job by its stable identifier.</summary>
    Task<PipelineJobRecord?> GetAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>Lists jobs in newest-first order.</summary>
    Task<IReadOnlyList<PipelineJobRecord>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Lists queued or running jobs whose lifecycle must be recovered by the background executor.</summary>
    Task<IReadOnlyList<PipelineJobRecord>> ListRecoverableAsync(CancellationToken cancellationToken = default);

    /// <summary>Creates or updates one job snapshot.</summary>
    Task UpsertAsync(PipelineJobRecord job, CancellationToken cancellationToken = default);

    /// <summary>Claims, cancels, or fails a job during startup only if its stored status is still queued.</summary>
    Task<bool> TryTransitionQueuedAsync(PipelineJobRecord job, CancellationToken cancellationToken = default);

    /// <summary>Atomically removes one durable job-history record and optionally its materialized segments.</summary>
    Task<PipelineJobDeletionResult> DeleteAsync(
        string jobId,
        bool removeRelatedSegments,
        CancellationToken cancellationToken = default);
}
