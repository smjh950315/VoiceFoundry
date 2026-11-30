namespace VoiceFoundry.Validation.M7;

using VoiceFoundry.Core.Models;
using VoiceFoundry.Validation.Reports;

public sealed record M7ValidationManifest
{
    public int SchemaVersion { get; init; } = 1;
    public required string ValidationSetId { get; init; }
    public required string Profile { get; init; }
    public string RunsDirectory { get; init; } = "runs";
    public string ReportsDirectory { get; init; } = "reports";
    public IReadOnlyList<M7ValidationCase> Cases { get; init; } = Array.Empty<M7ValidationCase>();
}

public sealed record M7ValidationCase
{
    public required string CaseId { get; init; }
    public required string Split { get; init; }
    public required string SourceAudio { get; init; }
    public required string LabelFile { get; init; }
    public string EvaluationMode { get; init; } = M7EvaluationModes.FullDiarization;
    public string Language { get; init; } = "en";
    public string? RunDirectory { get; init; }
    public IReadOnlyList<string> EnrollmentAudio { get; init; } = Array.Empty<string>();
    public M7RunArtifacts Artifacts { get; init; } = new();
}

public sealed record M7RunArtifacts
{
    public string ExtractedAudio { get; init; } = "extracted.wav";
    public string Vad { get; init; } = "vad.json";
    public string Diarization { get; init; } = "diarization.json";
    public string SpeakerMatches { get; init; } = "speaker-matches.json";
    public string Transcription { get; init; } = "transcription.json";
    public string Database { get; init; } = "database.sqlite";
}

public sealed record M7ReferenceLabels
{
    public int SchemaVersion { get; init; } = 1;
    public required string CaseId { get; init; }
    public required double DurationSeconds { get; init; }
    public required string TargetSpeaker { get; init; }
    public string LabelScope { get; init; } = M7LabelScopes.FullSpeakers;
    public IReadOnlyList<M7ExcludedInterval> ExcludedIntervals { get; init; } = Array.Empty<M7ExcludedInterval>();
    public IReadOnlyList<SpeechInterval> SpeechIntervals { get; init; } = Array.Empty<SpeechInterval>();
    public IReadOnlyList<SpeakerTurn> SpeakerTurns { get; init; } = Array.Empty<SpeakerTurn>();
    public IReadOnlyList<TranscriptSegment> TranscriptSegments { get; init; } = Array.Empty<TranscriptSegment>();
}

public sealed record M7ValidationProfile
{
    public int SchemaVersion { get; init; } = 1;
    public required string ProfileId { get; init; }
    public int Version { get; init; } = 1;
    public double IntervalIouMatchThreshold { get; init; } = 0.5;
    public double SpeakerTimeToleranceSeconds { get; init; } = 0.25;
    public M7VadRules Vad { get; init; } = new();
    public M7DiarizationRules Diarization { get; init; } = new();
    public M7SpeakerIdentificationRules SpeakerIdentification { get; init; } = new();
    public M7TranscriptionRules Transcription { get; init; } = new();
    public M7PersistenceRules Persistence { get; init; } = new();
    public M7TargetExtractionRules TargetExtraction { get; init; } = new();
    public M7ArtifactLineageRules ArtifactLineage { get; init; } = new();
}

public sealed record M7VadRules
{
    public double SpeechRecallMin { get; init; } = 0.85;
    public double SpeechPrecisionMin { get; init; } = 0.80;
}

public sealed record M7DiarizationRules
{
    public double DerMax { get; init; } = 0.25;
    public bool SpeakerCountMustMatch { get; init; } = true;
    public bool ExcludeOverlappingSpeech { get; init; }
}

public sealed record M7SpeakerIdentificationRules
{
    public double PrecisionMin { get; init; } = 0.90;
    public double RecallMin { get; init; } = 0.85;
}

public sealed record M7TranscriptionRules
{
    public double CharacterErrorRateMax { get; init; } = 0.25;
    public double TimeConstrainedCharacterErrorRateMax { get; init; } = 0.25;
    public double EmptyTranscriptRateMax { get; init; } = 0.05;
    public bool IgnoreWhitespace { get; init; } = true;
    public bool IgnorePunctuation { get; init; } = false;
}

public sealed record M7TargetExtractionRules
{
    public double ActivityPrecisionMin { get; init; } = 0.90;
    public double ActivityRecallMin { get; init; } = 0.85;
}

public sealed record M7ArtifactLineageRules
{
    public bool RequireSingleRun { get; init; } = true;
    public bool HashArtifacts { get; init; } = true;
}

public sealed record M7PersistenceRules
{
    public bool RequireSourceAudio { get; init; } = true;
    public bool RequireExtractedAudio { get; init; } = true;
    public bool RequireDatabase { get; init; } = true;
}

public static class M7EvaluationModes
{
    public const string FullDiarization = "full_diarization";
    public const string TargetExtraction = "target_extraction";
}

public static class M7LabelScopes
{
    public const string FullSpeakers = "full_speakers";
    public const string TargetSpeaker = "target_speaker";
}
