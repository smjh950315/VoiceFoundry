namespace VoiceFoundry.Core.Models;

/// <summary>Durable result of assigning speaker labels to one source audio artifact.</summary>
public sealed record SpeakerDiarizationRecord
{
    public required string RunId { get; init; }
    public required string SourceId { get; init; }
    /// <summary>Identifies the VAD result consumed by this diarization run.</summary>
    public string? InputRunId { get; init; }
    public required string Backend { get; init; }
    public required string Model { get; init; }
    public required string InputAudioPath { get; init; }
    public required string OutputPath { get; init; }
    public IReadOnlyList<SpeakerTurn> Turns { get; init; } = Array.Empty<SpeakerTurn>();
    public StageProvenance? Provenance { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
