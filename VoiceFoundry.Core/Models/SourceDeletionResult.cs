namespace VoiceFoundry.Core.Models;

/// <summary>Outcome of removing one source from the management catalog.</summary>
public sealed record SourceDeletionResult
{
    public bool SourceRemoved { get; init; }
    public int RemovedSegmentCount { get; init; }
    public int RemovedMetadataCount { get; init; }
}
