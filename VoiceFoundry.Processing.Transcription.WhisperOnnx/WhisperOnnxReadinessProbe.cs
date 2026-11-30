using VoiceFoundry.OrtAdapter;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Transcription.WhisperOnnx;

/// <summary>Validates the configured Whisper encoder and decoder through their selected providers.</summary>
public sealed class WhisperOnnxReadinessProbe : IPipelineStageReadinessProbe
{
    private readonly OnnxModelContractProbe _encoder;
    private readonly OnnxModelContractProbe _decoder;

    public WhisperOnnxReadinessProbe(
        string? modelPath,
        IOnnxSessionFactory sessionFactory)
    {
        var root = string.IsNullOrWhiteSpace(modelPath) ? null : Path.GetFullPath(modelPath);
        _encoder = new OnnxModelContractProbe(
            "Whisper encoder ONNX",
            root is null ? null : Path.Combine(root, "onnx", "encoder_model.onnx"),
            OnnxSessionProfiles.TranscriptionEncoder,
            "VoiceFoundry.Readiness.WhisperEncoder",
            sessionFactory,
            WhisperOnnxTranscriptionWorker.ValidateEncoder);
        _decoder = new OnnxModelContractProbe(
            "Whisper decoder ONNX",
            root is null ? null : Path.Combine(root, "onnx", "decoder_model.onnx"),
            OnnxSessionProfiles.TranscriptionDecoder,
            "VoiceFoundry.Readiness.WhisperDecoder",
            sessionFactory,
            session => _ = WhisperOnnxTranscriptionWorker.ValidateDecoder(session));
    }

    public PipelineStage Stage => PipelineStage.Transcribe;

    public ValueTask<PipelineStageReadinessProbeResult> CheckAsync(
        CancellationToken cancellationToken = default)
    {
        var encoder = _encoder.Check(cancellationToken);
        if (!encoder.Ready)
            return ValueTask.FromResult(new PipelineStageReadinessProbeResult(false, encoder.Message));

        var decoder = _decoder.Check(cancellationToken);
        return ValueTask.FromResult(new PipelineStageReadinessProbeResult(
            decoder.Ready,
            decoder.Ready ? $"{encoder.Message} {decoder.Message}" : decoder.Message));
    }
}
