namespace VoiceFoundry.Core.Abstration;

/// <summary>Legacy parameterless worker boundary retained for the original prototype API.</summary>
[Obsolete("Use the typed worker contracts in VoiceFoundry.Core.Abstractions instead.")]
public interface IVoiceFoundryWorker
{
    /// <summary>Runs the legacy worker without typed arguments or a structured result.</summary>
    Task RunAsync();
}
