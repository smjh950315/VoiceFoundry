namespace VoiceFoundry.Core.Models;

/// <summary>Reproducibility metadata captured for one persisted stage result.</summary>
public sealed record StageProvenance
{
    public required string Backend { get; init; }
    public string? Model { get; init; }
    public required string ConfigurationHash { get; init; }
    public string? InputContentHash { get; init; }
    public string? OutputContentHash { get; init; }
    public IReadOnlyList<StageExecutionProvider> ExecutionProviders { get; init; } = Array.Empty<StageExecutionProvider>();
}

/// <summary>Resolved execution-provider selection for one of a stage's model roles.</summary>
public sealed record StageExecutionProvider
{
    public required string Role { get; init; }
    public required string Provider { get; init; }
    public string? Device { get; init; }
}
