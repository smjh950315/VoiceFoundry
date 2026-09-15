using System.Text.Json.Serialization;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Pipeline;

public sealed record PipelineStageReadiness
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PipelineStage Stage { get; init; }
    public bool RequiredForAutomaticRun { get; init; }
    public bool Ready { get; init; }
    public required string Message { get; init; }
}

public sealed record PipelineReadinessReport
{
    public bool Ready { get; init; }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public PipelineStage MaximumAutomaticStage { get; init; }
    public bool DatabaseReady { get; init; }
    public bool PipelineOutputReady { get; init; }
    public bool DatasetOutputReady { get; init; }
    public PipelineJobDiarizationConfiguration? DiarizationConfiguration { get; init; }
    public IReadOnlyList<DiarizationExecutionProfileReadiness> DiarizationExecutionProfiles { get; init; } = Array.Empty<DiarizationExecutionProfileReadiness>();
    public required M7DiarizationValidationStatus DiarizationValidation { get; init; }
    public IReadOnlyList<PipelineStageReadiness> Stages { get; init; } = Array.Empty<PipelineStageReadiness>();
    public DateTimeOffset CheckedAt { get; init; }
}

public sealed record M7DiarizationValidationStatus
{
    public required string State { get; init; }
    public required string Message { get; init; }
    public string? ReportPath { get; init; }
    public string? ValidationSetId { get; init; }
    public DateTimeOffset? EvaluatedAt { get; init; }
    public bool? Passed { get; init; }
    public double? DiarizationErrorRate { get; init; }
    public double? DiarizationErrorRateLimit { get; init; }
    public bool? SpeakerCountMatches { get; init; }
}
