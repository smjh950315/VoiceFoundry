namespace VoiceFoundry.Core.Models;

public abstract record WorkerArguments
{
    public required string RunId { get; init; }
    public required SourceMedia Source { get; init; }
}

public sealed record ExtractAudioArguments : WorkerArguments
{
    public required string OutputDirectory { get; init; }
    public int SampleRate { get; init; } = 44_100;
    public int Channels { get; init; } = 1;
    public string AudioCodec { get; init; } = "pcm_s16le";
}

public sealed record SeparateAudioArguments : WorkerArguments
{
    public required AudioArtifact InputAudio { get; init; }
    public required string OutputDirectory { get; init; }
    public string Backend { get; init; } = "cyh_ort";
    public string Model { get; init; } = "htdemucs";
    public required string ModelPath { get; init; }
    public string Target { get; init; } = "vocals";
    public string Device { get; init; } = "auto";
    public double? SegmentSeconds { get; init; }
    public int Shifts { get; init; }
    public IReadOnlyList<string> ExtraArguments { get; init; } = Array.Empty<string>();
}

public sealed record VadArguments : WorkerArguments
{
    public required AudioArtifact InputAudio { get; init; }
    public required string OutputPath { get; init; }
    public string Backend { get; init; } = "silero";
    public int SampleRate { get; init; } = 16_000;
    public double Threshold { get; init; } = 0.5;
    public int MinSpeechDurationMilliseconds { get; init; } = 250;
    public int MinSilenceDurationMilliseconds { get; init; } = 150;
}

public sealed record DiarizationArguments : WorkerArguments
{
    public required AudioArtifact InputAudio { get; init; }
    public required IReadOnlyList<SpeechInterval> SpeechIntervals { get; init; }
    public required string OutputPath { get; init; }
    public string Backend { get; init; } = "single_speaker";
    public string Model { get; init; } = "development.single_speaker";
    public int? ExpectedSpeakerCount { get; init; }
    public int? MinimumSpeakerCount { get; init; }
    public int? MaximumSpeakerCount { get; init; }
    public string? SegmentationModelPath { get; init; }
    public string? EmbeddingModelPath { get; init; }
    public double EmbeddingDistanceThreshold { get; init; } = 0.7046;
}

public sealed record SpeakerIdentificationArguments : WorkerArguments
{
    public required AudioArtifact InputAudio { get; init; }
    public required IReadOnlyList<SpeakerTurn> SpeakerTurns { get; init; }
    public required IReadOnlyList<AudioArtifact> EnrollmentAudio { get; init; }
    public required string TargetSpeaker { get; init; }
    public required string OutputPath { get; init; }
    public string Backend { get; init; } = "speechbrain";
    public string Model { get; init; } = "speechbrain/spkrec-ecapa-voxceleb";
    public string? ModelPath { get; init; }
    public double Threshold { get; init; } = 0.25;
}

public sealed record TranscriptionArguments : WorkerArguments
{
    public required AudioArtifact InputAudio { get; init; }
    public required IReadOnlyList<SpeakerTurn> SpeakerTurns { get; init; }
    public required IReadOnlyList<SpeakerMatch> SpeakerMatches { get; init; }
    public required string OutputPath { get; init; }
    public string Backend { get; init; } = "whisperx";
    public string Model { get; init; } = "small";
    /// <summary>Directory containing the Whisper tokenizer files and ONNX model files.</summary>
    public string? ModelPath { get; init; }
    public string Language { get; init; } = "en";
    public string Device { get; init; } = "cpu";
    public string ComputeType { get; init; } = "int8";
    public bool AlignWords { get; init; } = true;
    public int BatchSize { get; init; } = 1;
    public int MaxTokens { get; init; } = 128;
}

public sealed record WordAlignmentArguments : WorkerArguments
{
    public required AudioArtifact InputAudio { get; init; }
    public required IReadOnlyList<TranscriptSegment> Transcripts { get; init; }
    public required string OutputPath { get; init; }
    public string Backend { get; init; } = "proportional";
    public bool RequireNonEmptyTranscript { get; init; } = true;
}

public sealed record QualityArguments : WorkerArguments
{
    public required AudioArtifact InputAudio { get; init; }
    public required IReadOnlyList<VoiceSegment> Segments { get; init; }
    public required string OutputPath { get; init; }
    public double MinimumDurationSeconds { get; init; } = 0.5;
    public double MaximumDurationSeconds { get; init; } = 20.0;
    public double? MinimumSnrDb { get; init; }
    public bool RequireTranscript { get; init; } = true;
    public bool RejectOverlap { get; init; } = true;
    public bool RequireSpeakerMatch { get; init; } = true;
}

public sealed record ReviewArguments : WorkerArguments
{
    public required IReadOnlyList<VoiceSegment> Segments { get; init; }
    public required string QueuePath { get; init; }
    public bool Required { get; init; } = true;
}

public sealed record ExportArguments : WorkerArguments
{
    public required IReadOnlyList<VoiceSegment> Segments { get; init; }
    public required string OutputDirectory { get; init; }
    public required string DatasetManifestPath { get; init; }
    public bool ExportAudio { get; init; } = true;
    public bool RequireAuthorization { get; init; } = true;
    public bool RequireReviewApproval { get; init; } = true;
    public string AudioFormat { get; init; } = "wav";
    public string? RequestedBy { get; init; }
}

public sealed record PipelineRunRequest
{
    public required SourceMedia Source { get; init; }
    public string? RunId { get; init; }
    public bool EnableSeparation { get; init; } = true;
    public bool RunReview { get; init; } = true;
    public bool RunExport { get; init; }
    public required ExtractAudioArguments Extract { get; init; }
    public SeparateAudioArguments? Separate { get; init; }
    public required VadArguments Vad { get; init; }
    public required DiarizationArguments Diarization { get; init; }
    public required SpeakerIdentificationArguments SpeakerIdentification { get; init; }
    public required TranscriptionArguments Transcription { get; init; }
    public required WordAlignmentArguments Alignment { get; init; }
    public required QualityArguments Quality { get; init; }
    public ReviewArguments? Review { get; init; }
    public ExportArguments? Export { get; init; }

    public string EffectiveRunId => string.IsNullOrWhiteSpace(RunId) ? Guid.NewGuid().ToString("N") : RunId;
}
