using VoiceFoundry.OrtAdapter;
using VoiceFoundry.OrtAdapter.Implementation.Cyh;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.SpeakerIdentification.EcapaOnnx;

/// <summary>Validates the configured ECAPA graph contract without running speaker identification.</summary>
public sealed class EcapaOnnxReadinessProbe : IPipelineStageReadinessProbe
{
    private readonly OnnxModelContractProbe _probe;

    public EcapaOnnxReadinessProbe(string? modelPath)
        : this(modelPath, CyhOrtSessionFactory.ForPolicy(OnnxSessionPolicy.CpuOnly))
    {
    }

    public EcapaOnnxReadinessProbe(
        string? modelPath,
        IOnnxSessionFactory sessionFactory)
    {
        _probe = new OnnxModelContractProbe(
            "ECAPA ONNX",
            modelPath,
            OnnxSessionProfiles.SpeakerIdentification,
            "VoiceFoundry.Readiness.Ecapa",
            sessionFactory,
            session => _ = EcapaOnnxSpeakerIdentificationWorker.ValidateModel(session));
    }

    public PipelineStage Stage => PipelineStage.SpeakerIdentification;

    public ValueTask<PipelineStageReadinessProbeResult> CheckAsync(
        CancellationToken cancellationToken = default)
    {
        var result = _probe.Check(cancellationToken);
        return ValueTask.FromResult(new PipelineStageReadinessProbeResult(result.Ready, result.Message));
    }
}
