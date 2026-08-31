namespace VoiceFoundry.Core.Models;

/// <summary>Durable result of assessing segments produced by one alignment run.</summary>
public sealed record QualityEvaluationRecord
{
    public required string RunId { get; init; }
    public required string SourceId { get; init; }
    /// <summary>Identifies the alignment result consumed by this quality run.</summary>
    public required string InputRunId { get; init; }
    public required string Backend { get; init; }
    public required string InputAudioPath { get; init; }
    public required string OutputPath { get; init; }
    public IReadOnlyList<VoiceSegment> Segments { get; init; } = Array.Empty<VoiceSegment>();
    public StageProvenance? Provenance { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
