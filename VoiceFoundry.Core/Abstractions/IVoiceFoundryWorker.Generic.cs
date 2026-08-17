using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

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
