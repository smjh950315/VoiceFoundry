namespace VoiceFoundry.Validation.Reports;

/// <summary>A source interval intentionally omitted from validation scoring, such as an unlabeled opening or ending.</summary>
public sealed record M7ExcludedInterval
{
    public required string Id { get; init; }
    public required double StartSeconds { get; init; }
    public required double EndSeconds { get; init; }
    public string? Reason { get; init; }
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
