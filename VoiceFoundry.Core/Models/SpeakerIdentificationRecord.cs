namespace VoiceFoundry.Core.Models;

/// <summary>Durable result of comparing diarized speaker turns with enrollment audio.</summary>
public sealed record SpeakerIdentificationRecord
{
    public required string RunId { get; init; }
    public required string SourceId { get; init; }
    /// <summary>Identifies the diarization result consumed by this identification run.</summary>
    public string? InputRunId { get; init; }
    public required string Backend { get; init; }
    public required string Model { get; init; }
    public required string InputAudioPath { get; init; }
    public IReadOnlyList<string> EnrollmentAudioPaths { get; init; } = Array.Empty<string>();
    public required string TargetSpeaker { get; init; }
    public required string OutputPath { get; init; }
    public IReadOnlyList<SpeakerMatch> Matches { get; init; } = Array.Empty<SpeakerMatch>();
    public StageProvenance? Provenance { get; init; }
    public DateTimeOffset CompletedAt { get; init; }
}
