namespace VoiceFoundry.Core.Abstration;

/// <summary>Legacy alias for the diarization worker interface.</summary>
[Obsolete("Use IDiarizationWorker from VoiceFoundry.Core.Abstractions.")]
public interface IDiarizationWorker : IVoiceFoundryWorker
{
}
