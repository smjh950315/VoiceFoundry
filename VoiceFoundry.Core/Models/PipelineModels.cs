namespace VoiceFoundry.Core.Models;

public enum PipelineStage
{
    Extract,
    Separate,
    Vad,
    Diarize,
    SpeakerIdentification,
    Transcribe,
    Align,
    Quality,
    Review,
    Export,
}

public enum WorkerStatus
{
    Completed,
    Skipped,
    Blocked,
    Failed,
}

public enum ReviewStatus
{
    Pending,
    Approved,
    Rejected,
    NeedsRevision,
}

public enum AuthorizationStatus
{
    Pending,
    Authorized,
    Rejected,
}

public sealed record SourceMedia
{
    public required string Id { get; init; }
    public required string Path { get; init; }
    public string? FileName { get; init; }
    public string? ContentHash { get; init; }
}

public sealed record AudioArtifact
{
    public required string Path { get; init; }
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public TimeSpan Duration { get; init; }
    public string? ContentHash { get; init; }
}

public sealed record SpeechInterval
{
    public required string Id { get; init; }
    public required double StartSeconds { get; init; }
    public required double EndSeconds { get; init; }
    public double? SpeechProbability { get; init; }
}

public sealed record SpeakerTurn
{
    public required string Id { get; init; }
    public required double StartSeconds { get; init; }
    public required double EndSeconds { get; init; }
    public required string Speaker { get; init; }
    public double? Confidence { get; init; }
    public bool Overlap { get; init; }
}

public sealed record SpeakerMatch
{
    public required string SegmentId { get; init; }
    public required string TargetSpeaker { get; init; }
    public bool IsMatch { get; init; }
    public double? Confidence { get; init; }
}

public sealed record WordTiming
{
    public required string Word { get; init; }
    public required double StartSeconds { get; init; }
    public required double EndSeconds { get; init; }
    public double? Confidence { get; init; }
}

public sealed record TranscriptSegment
{
    public required string Id { get; init; }
    public required double StartSeconds { get; init; }
    public required double EndSeconds { get; init; }
    public required string Text { get; init; }
    public IReadOnlyList<WordTiming> Words { get; init; } = Array.Empty<WordTiming>();
    public string? Language { get; init; }
    public double? Confidence { get; init; }
}

public sealed record QualityAssessment
{
    public bool Accepted { get; init; }
    public IReadOnlyList<string> Flags { get; init; } = Array.Empty<string>();
    public double? SnrDb { get; init; }
    public double? SpeechRatio { get; init; }
    public bool? Clipped { get; init; }
    public bool? Overlap { get; init; }
}

public sealed record ReviewDecision
{
    public ReviewStatus Status { get; init; } = ReviewStatus.Pending;
    public string? Reviewer { get; init; }
    public string? Notes { get; init; }
    public DateTimeOffset? ReviewedAt { get; init; }
}

public sealed record AuthorizationDecision
{
    public AuthorizationStatus Status { get; init; } = AuthorizationStatus.Pending;
    public string? Reviewer { get; init; }
    public string? Reason { get; init; }
    public DateTimeOffset? DecidedAt { get; init; }
}

public sealed record EnrollmentDecision
{
    public bool Selected { get; init; }
    public string? SelectedBy { get; init; }
    public string? Notes { get; init; }
    public DateTimeOffset? SelectedAt { get; init; }
}

public sealed record VoiceSegment
{
    public required string Id { get; init; }
    public required string SourceId { get; init; }
    /// <summary>The pipeline execution that materialized this segment. For Web-managed runs this is the job ID.</summary>
    public string? PipelineRunId { get; init; }
    public required double StartSeconds { get; init; }
    public required double EndSeconds { get; init; }
    public string? AudioPath { get; init; }
    public string? Speaker { get; init; }
    public string? TargetSpeaker { get; init; }
    public bool? SpeakerMatch { get; init; }
    public double? SpeakerConfidence { get; init; }
    public string Text { get; init; } = string.Empty;
    public IReadOnlyList<WordTiming> Words { get; init; } = Array.Empty<WordTiming>();
    public QualityAssessment? Quality { get; init; }
    public ReviewDecision Review { get; init; } = new();
    public AuthorizationDecision Authorization { get; init; } = new();
    public EnrollmentDecision Enrollment { get; init; } = new();
}

public sealed record ExportedDataset
{
    public string? DatasetId { get; init; }
    public string? RunId { get; init; }
    public string? RequestedBy { get; init; }
    public required string ManifestPath { get; init; }
    public IReadOnlyList<string> AudioPaths { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SourceIds { get; init; } = Array.Empty<string>();
    public int RecordCount { get; init; }
    public string? ManifestHash { get; init; }
    public StageProvenance? Provenance { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
}

public sealed record WorkerDiagnostic
{
    public required string Message { get; init; }
    public string? Code { get; init; }
    public bool IsError { get; init; }
}

public sealed record WorkerResult<T>
{
    public required WorkerStatus Status { get; init; }
    public T? Output { get; init; }
    public string? Message { get; init; }
    public IReadOnlyList<WorkerDiagnostic> Diagnostics { get; init; } = Array.Empty<WorkerDiagnostic>();

    public bool IsSuccessful => Status is WorkerStatus.Completed or WorkerStatus.Skipped;

    public static WorkerResult<T> Completed(T output, string? message = null) => new()
    {
        Status = WorkerStatus.Completed,
        Output = output,
        Message = message,
    };

    public static WorkerResult<T> Skipped(T? output = default, string? message = null) => new()
    {
        Status = WorkerStatus.Skipped,
        Output = output,
        Message = message,
    };

    public static WorkerResult<T> Blocked(string message, string? code = null) => new()
    {
        Status = WorkerStatus.Blocked,
        Message = message,
        Diagnostics = new[] { new WorkerDiagnostic { Message = message, Code = code, IsError = true } },
    };

    public static WorkerResult<T> Failed(string message, string? code = null) => new()
    {
        Status = WorkerStatus.Failed,
        Message = message,
        Diagnostics = new[] { new WorkerDiagnostic { Message = message, Code = code, IsError = true } },
    };
}

public sealed record PipelineStageResult
{
    public required PipelineStage Stage { get; init; }
    public required WorkerStatus Status { get; init; }
    public string? Message { get; init; }
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset FinishedAt { get; init; }
    public IReadOnlyList<WorkerDiagnostic> Diagnostics { get; init; } = Array.Empty<WorkerDiagnostic>();
}

public sealed record PipelineRunResult
{
    public required string RunId { get; init; }
    public required SourceMedia Source { get; init; }
    public required WorkerStatus Status { get; init; }
    public IReadOnlyList<PipelineStageResult> Stages { get; init; } = Array.Empty<PipelineStageResult>();
    public IReadOnlyList<VoiceSegment> Segments { get; init; } = Array.Empty<VoiceSegment>();
    public ExportedDataset? Export { get; init; }
}
