using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Extracts a normalized audio artifact from source media.</summary>
public interface IAudioExtractor : IVoiceFoundryWorker<ExtractAudioArguments, AudioArtifact>
{
}
