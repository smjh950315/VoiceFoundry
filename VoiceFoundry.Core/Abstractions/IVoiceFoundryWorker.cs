using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>
/// Identifies a pipeline worker and the stage it implements.
/// Concrete workers belong in adapter projects; Core only defines their stable boundary.
/// </summary>
public interface IVoiceFoundryWorker
{
    /// <summary>Gets the human-readable worker or provider name.</summary>
    string Name { get; }

    /// <summary>Gets the pipeline stage owned by this worker.</summary>
    PipelineStage Stage { get; }
}

/// <summary>
/// Executes one typed pipeline stage with explicit arguments and a structured result.
/// </summary>
/// <typeparam name="TArguments">The immutable input contract for the stage.</typeparam>
/// <typeparam name="TOutput">The stage output contract.</typeparam>
public interface IVoiceFoundryWorker<in TArguments, TOutput> : IVoiceFoundryWorker
    where TArguments : WorkerArguments
{
    /// <summary>
    /// Runs the worker. Implementations should honor cancellation and avoid leaking provider-specific types.
    /// </summary>
    Task<WorkerResult<TOutput>> RunAsync(
        TArguments arguments,
        CancellationToken cancellationToken = default);
}
