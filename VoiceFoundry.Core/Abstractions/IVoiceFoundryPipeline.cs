using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>
/// Composes the typed workers into the canonical VoiceFoundry processing flow.
/// This interface owns orchestration contracts, not provider or storage implementations.
/// </summary>
public interface IVoiceFoundryPipeline
{
    /// <summary>Runs the configured pipeline for one source media item.</summary>
    Task<PipelineRunResult> RunAsync(
        PipelineRunRequest request,
        CancellationToken cancellationToken = default);
}
