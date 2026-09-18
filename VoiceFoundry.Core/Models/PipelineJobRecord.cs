namespace VoiceFoundry.Core.Models;

/// <summary>Durable management record for one requested pipeline execution.</summary>
public sealed record PipelineJobRecord
{
    public required string JobId { get; init; }
    public required string SourceId { get; init; }
    public required string Profile { get; init; }
    /// <summary>Immutable resolved M4 configuration used by this job. Older records may not contain it.</summary>
    public PipelineJobDiarizationConfiguration? DiarizationConfiguration { get; init; }
    /// <summary>When set, only this available stage is executed.</summary>
    public PipelineStage? RequestedStage { get; init; }
    /// <summary>The prior management job from which this rerun was requested.</summary>
    public string? ParentJobId { get; init; }
    /// <summary>The persisted upstream run consumed by the requested stage.</summary>
    public string? InputRunId { get; init; }
    public PipelineJobStatus Status { get; init; } = PipelineJobStatus.Queued;
    public DateTimeOffset QueuedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public PipelineStage? CurrentStage { get; init; }
    public string? Message { get; init; }
    public PipelineRunResult? Result { get; init; }
}

/// <summary>Outcome of removing one terminal management job.</summary>
public sealed record PipelineJobDeletionResult
{
    public bool JobRemoved { get; init; }
    public int RemovedSegmentCount { get; init; }
}
