namespace VoiceFoundry.Core.Models;

/// <summary>Durable result of aligning one persisted transcription run.</summary>
public sealed record WordAlignmentRecord
{
    public required string RunId { get; init; }
    public required string SourceId { get; init; }
    /// <summary>Identifies the transcription result consumed by this alignment run.</summary>
    public required string InputRunId { get; init; }
    public required string Backend { get; init; }
    public required string InputAudioPath { get; init; }
    public required string OutputPath { get; init; }
    public IReadOnlyList<TranscriptSegment> Segments { get; init; } = Array.Empty<TranscriptSegment>();
    public StageProvenance? Provenance { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
