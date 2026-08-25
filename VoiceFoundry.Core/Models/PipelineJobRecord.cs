namespace VoiceFoundry.Core.Models;

/// <summary>Durable management record for one requested pipeline execution.</summary>
public sealed record PipelineJobRecord
{
    public required string JobId { get; init; }
    public required string SourceId { get; init; }
    public required string Profile { get; init; }
    public PipelineJobStatus Status { get; init; } = PipelineJobStatus.Queued;
    public DateTimeOffset QueuedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; init; }
    public DateTimeOffset? FinishedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public PipelineStage? CurrentStage { get; init; }
    public string? Message { get; init; }
    public PipelineRunResult? Result { get; init; }
}
