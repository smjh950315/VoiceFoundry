using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

/// <summary>Queues and controls Web-managed pipeline executions.</summary>
public interface IPipelineJobService
{
    /// <summary>Queues the runnable development pipeline for one source.</summary>
    Task<PipelineJobRecord> QueueAsync(string sourceId, CancellationToken cancellationToken = default);

    /// <summary>Queues the pipeline with explicit M4 values captured for this job.</summary>
    Task<PipelineJobRecord> QueueAsync(
        string sourceId,
        PipelineJobDiarizationOptions diarization,
        CancellationToken cancellationToken = default);

    /// <summary>Queues one available stage using the latest compatible upstream result.</summary>
    Task<PipelineJobRecord> QueueStageAsync(
        string sourceId,
        PipelineStage stage,
        string? parentJobId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Queues the next available stage from the current job's persisted result.</summary>
    Task<PipelineJobRecord?> QueueNextStageAsync(
        string jobId,
        CancellationToken cancellationToken = default);

    /// <summary>Requests cancellation of one queued or running job.</summary>
    Task<PipelineJobRecord?> CancelAsync(string jobId, CancellationToken cancellationToken = default);

    /// <summary>Removes one terminal job and optionally segments materialized by that job.</summary>
    Task<PipelineJobDeletionResult> DeleteAsync(
        string jobId,
        bool removeRelatedSegments = false,
        CancellationToken cancellationToken = default);
}
