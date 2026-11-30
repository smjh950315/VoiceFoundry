using VoiceFoundry.OrtAdapter;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting;

/// <summary>Resolved settings for the Web-managed runnable pipeline profile.</summary>
public sealed record VoiceFoundryPipelineOptions(string OutputRoot)
{
    public OnnxSessionPolicy OnnxSessionPolicy { get; init; } = OnnxSessionPolicy.CpuOnly;
    public PipelineStage MaximumAutomaticStage { get; init; } = PipelineStage.Diarize;
    public bool EnableSeparation { get; init; }
    public string SeparationBackend { get; init; } = "cyh_ort";
    public string? SeparationModelPath { get; init; }
    public string? SeparationExecutablePath { get; init; }
    public string? SeparationWorkingDirectory { get; init; }
    public int SeparationTimeoutSeconds { get; init; } = 7200;
    public string SeparationTarget { get; init; } = "vocals";
    public string VadBackend { get; init; } = "energy";
    public int VadSampleRate { get; init; } = 44_100;
    public double VadThreshold { get; init; } = 0.02;
    public string? VadExecutablePath { get; init; }
    public string? VadWorkingDirectory { get; init; }
    public int VadTimeoutSeconds { get; init; } = 1800;
    public string DiarizationBackend { get; init; } = "single_speaker";
    public string? DiarizationSegmentationModelPath { get; init; }
    public string? DiarizationEmbeddingModelPath { get; init; }
    public double DiarizationEmbeddingDistanceThreshold { get; init; } = 0.7046;
    public int? ExpectedSpeakerCount { get; init; } = 1;
    public int? MinimumSpeakerCount { get; init; } = 1;
    public int? MaximumSpeakerCount { get; init; } = 1;
    public string? SpeakerIdentificationModelPath { get; init; }
    public IReadOnlyList<string> EnrollmentAudioPaths { get; init; } = Array.Empty<string>();
    public string? TargetSpeaker { get; init; }
    public double SpeakerIdentificationThreshold { get; init; } = 0.25;
    public string SpeakerIdentificationScoringMode { get; init; } = "turn";
    public double SpeakerIdentificationMinimumScoringDurationSeconds { get; init; } = 1.0;
    public string? TranscriptionModelPath { get; init; }
    public string TranscriptionLanguage { get; init; } = "en";
    public int TranscriptionBatchSize { get; init; } = 4;
    public int TranscriptionMaxTokens { get; init; } = 128;
    public string TranscriptionCheckpointDirectory { get; init; } = Path.Combine(OutputRoot, ".checkpoints", "transcription");
    public string AlignmentBackend { get; init; } = "proportional";
    /// <summary>Minimum accepted duration, also applied before speaker identification and transcription.</summary>
    public double QualityMinimumDurationSeconds { get; init; } = 1.0;
    public double QualityMaximumDurationSeconds { get; init; } = 20;
    public double? QualityMinimumSnrDb { get; init; }
    public bool QualityRequireTranscript { get; init; } = true;
    public bool QualityRejectOverlap { get; init; } = true;
    public bool QualityRequireSpeakerMatch { get; init; } = true;

    public bool IsStageConfigured(PipelineStage stage) => stage switch
    {
        PipelineStage.Extract or PipelineStage.Vad or PipelineStage.Quality => true,
        PipelineStage.Separate => EnableSeparation &&
            (string.Equals(SeparationBackend, "cyh_ort", StringComparison.OrdinalIgnoreCase)
                ? !string.IsNullOrWhiteSpace(SeparationModelPath)
                : string.Equals(SeparationBackend, "python", StringComparison.OrdinalIgnoreCase) &&
                  !string.IsNullOrWhiteSpace(SeparationExecutablePath)),
        PipelineStage.Diarize => string.Equals(DiarizationBackend, "single_speaker", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(DiarizationBackend, "community1_onnx", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(DiarizationSegmentationModelPath) &&
            !string.IsNullOrWhiteSpace(DiarizationEmbeddingModelPath),
        PipelineStage.SpeakerIdentification => !string.IsNullOrWhiteSpace(SpeakerIdentificationModelPath) &&
            EnrollmentAudioPaths.Count > 0 && !string.IsNullOrWhiteSpace(TargetSpeaker),
        PipelineStage.Transcribe => !string.IsNullOrWhiteSpace(TranscriptionModelPath),
        PipelineStage.Align => string.Equals(AlignmentBackend, "proportional", StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    public PipelineStage? GetNextStage(PipelineStage stage)
    {
        var next = stage switch
        {
            PipelineStage.Extract when EnableSeparation => PipelineStage.Separate,
            PipelineStage.Extract => PipelineStage.Vad,
            PipelineStage.Separate => PipelineStage.Vad,
            PipelineStage.Vad => PipelineStage.Diarize,
            PipelineStage.Diarize => PipelineStage.SpeakerIdentification,
            PipelineStage.SpeakerIdentification => PipelineStage.Transcribe,
            PipelineStage.Transcribe => PipelineStage.Align,
            PipelineStage.Align => PipelineStage.Quality,
            _ => (PipelineStage?)null,
        };
        return next is { } value && IsStageConfigured(value) ? value : null;
    }
}
