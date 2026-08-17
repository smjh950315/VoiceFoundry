using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Persists or applies human review decisions to quality-checked segments.</summary>
public interface IReviewWorker : IVoiceFoundryWorker<ReviewArguments, IReadOnlyList<VoiceSegment>>
{
}
