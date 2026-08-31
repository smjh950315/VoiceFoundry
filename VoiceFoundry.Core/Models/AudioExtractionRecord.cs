namespace VoiceFoundry.Core.Models;

/// <summary>Durable result of extracting normalized audio from one source.</summary>
public sealed record AudioExtractionRecord
{
    public required string RunId { get; init; }
    public required string SourceId { get; init; }
    public required AudioArtifact Artifact { get; init; }
    public StageProvenance? Provenance { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
