using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Assigns anonymous speaker labels to speech intervals.</summary>
public interface IDiarizationWorker : IVoiceFoundryWorker<DiarizationArguments, IReadOnlyList<SpeakerTurn>>
{
}
