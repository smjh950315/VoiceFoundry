namespace VoiceFoundry.Core.Models;

/// <summary>Durable result of a transcription worker run.</summary>
public sealed record TranscriptionRecord
{
    public required string RunId { get; init; }
    public required string SourceId { get; init; }
    /// <summary>Identifies the speaker-identification result consumed by this transcription run.</summary>
    public string? InputRunId { get; init; }
    public required string Backend { get; init; }
    public required string Model { get; init; }
    public required string InputAudioPath { get; init; }
    public required string OutputPath { get; init; }
    public string Language { get; init; } = "en";
    public IReadOnlyList<TranscriptSegment> Segments { get; init; } = Array.Empty<TranscriptSegment>();
    public StageProvenance? Provenance { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
