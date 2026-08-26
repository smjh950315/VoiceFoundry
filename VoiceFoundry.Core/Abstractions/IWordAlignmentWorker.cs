using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Produces word-level timing for already-decoded transcript segments.</summary>
public interface IWordAlignmentWorker : IVoiceFoundryWorker<WordAlignmentArguments, IReadOnlyList<TranscriptSegment>>
{
}
