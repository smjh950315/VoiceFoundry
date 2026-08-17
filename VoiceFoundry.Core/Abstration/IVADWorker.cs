namespace VoiceFoundry.Core.Abstration;

/// <summary>Legacy alias for the VAD worker interface.</summary>
[Obsolete("Use IVadWorker; this name preserves the original acronym casing for source compatibility.")]
public interface IVADWorker : IVoiceFoundryWorker
{
}
