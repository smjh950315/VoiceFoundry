namespace VoiceFoundry.Core.Models;

/// <summary>Durable result of comparing diarized speaker turns with enrollment audio.</summary>
public sealed record SpeakerIdentificationRecord
{
    public required string RunId { get; init; }
    public required string SourceId { get; init; }
    public required string Backend { get; init; }
    public required string Model { get; init; }
    public required string InputAudioPath { get; init; }
    public IReadOnlyList<string> EnrollmentAudioPaths { get; init; } = Array.Empty<string>();
    public required string TargetSpeaker { get; init; }
    public required string OutputPath { get; init; }
    public IReadOnlyList<SpeakerMatch> Matches { get; init; } = Array.Empty<SpeakerMatch>();
    public DateTimeOffset CompletedAt { get; init; }
}
