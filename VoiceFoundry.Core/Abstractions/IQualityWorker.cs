using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Evaluates transcript/audio segments and attaches quality flags and acceptance decisions.</summary>
public interface IQualityWorker : IVoiceFoundryWorker<QualityArguments, IReadOnlyList<VoiceSegment>>
{
}
