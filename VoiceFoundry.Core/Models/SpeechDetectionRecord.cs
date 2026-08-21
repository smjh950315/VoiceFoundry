namespace VoiceFoundry.Core.Models;

/// <summary>Durable result of voice-activity detection for one pipeline run.</summary>
public sealed record SpeechDetectionRecord
{
    public required string RunId { get; init; }
    public required string SourceId { get; init; }
    public required string OutputPath { get; init; }
    public IReadOnlyList<SpeechInterval> Intervals { get; init; } = Array.Empty<SpeechInterval>();
    public DateTimeOffset CompletedAt { get; init; }
}
