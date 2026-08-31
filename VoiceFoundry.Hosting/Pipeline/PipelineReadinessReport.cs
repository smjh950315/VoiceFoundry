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
    public IReadOnlyList<PipelineStageReadiness> Stages { get; init; } = Array.Empty<PipelineStageReadiness>();
    public DateTimeOffset CheckedAt { get; init; }
}
