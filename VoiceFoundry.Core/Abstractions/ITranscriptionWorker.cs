using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Produces transcript segments and optional word-level timing.</summary>
public interface ITranscriptionWorker : IVoiceFoundryWorker<TranscriptionArguments, IReadOnlyList<TranscriptSegment>>
{
}
