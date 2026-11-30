using VoiceFoundry.OrtAdapter;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Separation.CyhOrt;

/// <summary>Validates the configured HT-Demucs graph through its selected execution provider.</summary>
public sealed class DemucsOnnxReadinessProbe : IPipelineStageReadinessProbe
{
    private readonly OnnxModelContractProbe _probe;

    public DemucsOnnxReadinessProbe(
        string? modelPath,
        IOnnxSessionFactory sessionFactory)
    {
        _probe = new OnnxModelContractProbe(
            "HT-Demucs ONNX",
            modelPath,
            OnnxSessionProfiles.Separation,
            "VoiceFoundry.Readiness.Demucs",
            sessionFactory,
            DemucsVocalSeparator.ValidateModel);
    }

    public PipelineStage Stage => PipelineStage.Separate;

    public ValueTask<PipelineStageReadinessProbeResult> CheckAsync(
        CancellationToken cancellationToken = default)
    {
        var result = _probe.Check(cancellationToken);
        return ValueTask.FromResult(new PipelineStageReadinessProbeResult(result.Ready, result.Message));
    }
}
