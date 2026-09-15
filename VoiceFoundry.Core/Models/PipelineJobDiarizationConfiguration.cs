namespace VoiceFoundry.Core.Models;

/// <summary>Resolved M4 settings captured when a management job is queued.</summary>
public sealed record PipelineJobDiarizationConfiguration
{
    public required string Backend { get; init; }
    /// <summary>The configured profile identifier used to resolve the captured provider roles.</summary>
    public string? ExecutionProfileId { get; init; }
    public string? SegmentationModelPath { get; init; }
    public string? EmbeddingModelPath { get; init; }
    public double EmbeddingDistanceThreshold { get; init; }
    public int? ExpectedSpeakerCount { get; init; }
    public int? MinimumSpeakerCount { get; init; }
    public int? MaximumSpeakerCount { get; init; }
    public IReadOnlyList<StageExecutionProvider> ExecutionProviders { get; init; } = Array.Empty<StageExecutionProvider>();
    public required string ConfigurationHash { get; init; }
}

/// <summary>User-adjustable M4 values accepted when a management job is queued.</summary>
public sealed record PipelineJobDiarizationOptions
{
    public required double EmbeddingDistanceThreshold { get; init; }
    public string? ExecutionProfileId { get; init; }
    public int? ExpectedSpeakerCount { get; init; }
    public int? MinimumSpeakerCount { get; init; }
    public int? MaximumSpeakerCount { get; init; }
}
