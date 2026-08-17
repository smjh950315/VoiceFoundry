using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Separates a vocal or speech candidate track from the input audio.</summary>
public interface IVocalSeparator : IVoiceFoundryWorker<SeparateAudioArguments, AudioArtifact>
{
}
