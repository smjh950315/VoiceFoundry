namespace VoiceFoundry.Validation.M7;

using VoiceFoundry.Core.Models;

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

/// <summary>A source interval intentionally omitted from validation scoring, such as an unlabeled opening or ending.</summary>
public sealed record M7ExcludedInterval
{
    public required string Id { get; init; }
    public required double StartSeconds { get; init; }
    public required double EndSeconds { get; init; }
    public string? Reason { get; init; }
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

public sealed record M7MetricResult
{
    public required string Name { get; init; }
    public double? Value { get; init; }
    public double? Limit { get; init; }
    public required string Comparison { get; init; }
    public required bool Passed { get; init; }
    public string? Details { get; init; }
}

public sealed record M7StageEvaluation
{
    public required bool Passed { get; init; }
    public IReadOnlyList<M7MetricResult> Metrics { get; init; } = Array.Empty<M7MetricResult>();
}

public sealed record M7CaseEvaluation
{
    public required string CaseId { get; init; }
    public required string Split { get; init; }
    public required string EvaluationMode { get; init; }
    public required bool Passed { get; init; }
    public string? RunDirectory { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, M7StageEvaluation> Stages { get; init; } =
        new Dictionary<string, M7StageEvaluation>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyDictionary<string, string> ArtifactSha256 { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public M7CaseReview? Review { get; init; }
}

/// <summary>Review-ready evidence derived from the exact artifacts evaluated for one case.</summary>
public sealed record M7CaseReview
{
    public required string AudioPath { get; init; }
    public IReadOnlyList<M7ExcludedInterval> ExcludedIntervals { get; init; } = Array.Empty<M7ExcludedInterval>();
    public M7DiarizationDiagnostics? Diarization { get; init; }
    public IReadOnlyList<M7TranscriptionComparison> TranscriptionComparisons { get; init; } =
        Array.Empty<M7TranscriptionComparison>();
}

public sealed record M7DiarizationDiagnostics
{
    public double ExcludedTimelineSeconds { get; init; }
    public double ExcludedOverlapTimelineSeconds { get; init; }
    public double ExcludedBoundaryCollarTimelineSeconds { get; init; }
    public double ReferenceTimelineSeconds { get; init; }
    public double MissedSpeakerSeconds { get; init; }
    public double FalseAlarmSpeakerSeconds { get; init; }
    public double ConfusionSpeakerSeconds { get; init; }
    public double MissedSpeakerRate { get; init; }
    public double FalseAlarmSpeakerRate { get; init; }
    public double ConfusionSpeakerRate { get; init; }
    public int ReferenceSpeakerCount { get; init; }
    public int PredictedSpeakerCount { get; init; }
    public int MatchedSpeakerCount { get; init; }
    public IReadOnlyList<string> UnmatchedReferenceSpeakers { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> UnmatchedPredictedSpeakers { get; init; } = Array.Empty<string>();
    public IReadOnlyList<M7SpeakerMapping> SpeakerMappings { get; init; } = Array.Empty<M7SpeakerMapping>();
    public IReadOnlyList<M7DiarizationErrorSegment> ErrorSegments { get; init; } =
        Array.Empty<M7DiarizationErrorSegment>();
}

public sealed record M7SpeakerMapping
{
    public required string PredictedSpeaker { get; init; }
    public string? ReferenceSpeaker { get; init; }
    public double OverlapSeconds { get; init; }
}

public sealed record M7DiarizationErrorSegment
{
    public required string Id { get; init; }
    public required string ErrorType { get; init; }
    public double StartSeconds { get; init; }
    public double EndSeconds { get; init; }
    public IReadOnlyList<string> ReferenceSpeakers { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> PredictedSpeakers { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> MappedPredictedSpeakers { get; init; } = Array.Empty<string>();
}

public sealed record M7TranscriptionComparison
{
    public required string Id { get; init; }
    public required string Status { get; init; }
    public double StartSeconds { get; init; }
    public double EndSeconds { get; init; }
    public double? PredictedStartSeconds { get; init; }
    public double? PredictedEndSeconds { get; init; }
    public double? ReferenceStartSeconds { get; init; }
    public double? ReferenceEndSeconds { get; init; }
    public string? PredictedText { get; init; }
    public string? ReferenceText { get; init; }
    public string? PredictedSpeaker { get; init; }
    public string? ReferenceSpeaker { get; init; }
    public double? IntervalIou { get; init; }
}

public sealed record M7EvaluationReport
{
    public int SchemaVersion { get; init; } = 3;
    public required string ValidationSetId { get; init; }
    public required string ProfileId { get; init; }
    public int ProfileVersion { get; init; }
    public required string ManifestPath { get; init; }
    public required string ProfilePath { get; init; }
    public required string ReportPath { get; init; }
    public required string ManifestSha256 { get; init; }
    public required string ProfileSha256 { get; init; }
    public DateTimeOffset EvaluatedAt { get; init; }
    public bool Passed { get; init; }
    public int CaseCount { get; init; }
    public int PassedCaseCount { get; init; }
    public IReadOnlyList<M7CaseEvaluation> Cases { get; init; } = Array.Empty<M7CaseEvaluation>();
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
