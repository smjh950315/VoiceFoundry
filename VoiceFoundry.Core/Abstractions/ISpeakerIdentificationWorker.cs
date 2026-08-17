using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Compares diarized speech against enrollment audio and identifies target-speaker matches.</summary>
public interface ISpeakerIdentificationWorker : IVoiceFoundryWorker<SpeakerIdentificationArguments, IReadOnlyList<SpeakerMatch>>
{
}
