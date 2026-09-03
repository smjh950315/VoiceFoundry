using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Validates provider-specific configuration that cannot be checked by the host alone.</summary>
public interface IPipelineStageReadinessProbe
{
    PipelineStage Stage { get; }

    ValueTask<PipelineStageReadinessProbeResult> CheckAsync(
        CancellationToken cancellationToken = default);
}
