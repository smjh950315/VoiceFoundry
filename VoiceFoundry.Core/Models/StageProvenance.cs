namespace VoiceFoundry.Core.Models;

/// <summary>Reproducibility metadata captured for one persisted stage result.</summary>
public sealed record StageProvenance
{
    public required string Backend { get; init; }
    public string? Model { get; init; }
    public required string ConfigurationHash { get; init; }
    public string? InputContentHash { get; init; }
    public string? OutputContentHash { get; init; }
}
