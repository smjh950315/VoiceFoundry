using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

/// <summary>Queues and controls Web-managed pipeline executions.</summary>
public interface IPipelineJobService
{
    /// <summary>Queues the runnable development pipeline for one source.</summary>
    Task<PipelineJobRecord> QueueAsync(string sourceId, CancellationToken cancellationToken = default);

    /// <summary>Queues one available stage using the latest compatible upstream result.</summary>
    Task<PipelineJobRecord> QueueStageAsync(
        string sourceId,
        PipelineStage stage,
        string? parentJobId = null,
        CancellationToken cancellationToken = default);

    /// <summary>Requests cancellation of one queued or running job.</summary>
    Task<PipelineJobRecord?> CancelAsync(string jobId, CancellationToken cancellationToken = default);
}
