using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Finds speech intervals in an audio artifact.</summary>
public interface IVadWorker : IVoiceFoundryWorker<VadArguments, IReadOnlyList<SpeechInterval>>
{
}
