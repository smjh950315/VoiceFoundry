namespace VoiceFoundry.Core.Models;

/// <summary>Durable result of separating one source audio artifact into a target stem.</summary>
public sealed record AudioSeparationRecord
{
    public required string RunId { get; init; }
    public required string SourceId { get; init; }
    public required string Backend { get; init; }
    public required string Model { get; init; }
    public required string Target { get; init; }
    public required string InputAudioPath { get; init; }
    public required AudioArtifact Output { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
