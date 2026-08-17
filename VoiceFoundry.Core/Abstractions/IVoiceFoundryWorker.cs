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
