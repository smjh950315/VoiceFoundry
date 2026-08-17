using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Extracts a normalized audio artifact from source media.</summary>
public interface IAudioExtractor : IVoiceFoundryWorker<ExtractAudioArguments, AudioArtifact>
{
}

/// <summary>Separates a vocal or speech candidate track from the input audio.</summary>
public interface IVocalSeparator : IVoiceFoundryWorker<SeparateAudioArguments, AudioArtifact>
{
}

/// <summary>Finds speech intervals in an audio artifact.</summary>
public interface IVadWorker : IVoiceFoundryWorker<VadArguments, IReadOnlyList<SpeechInterval>>
{
}

/// <summary>Assigns anonymous speaker labels to speech intervals.</summary>
public interface IDiarizationWorker : IVoiceFoundryWorker<DiarizationArguments, IReadOnlyList<SpeakerTurn>>
{
}

/// <summary>Compares diarized speech against enrollment audio and identifies target-speaker matches.</summary>
public interface ISpeakerIdentificationWorker : IVoiceFoundryWorker<SpeakerIdentificationArguments, IReadOnlyList<SpeakerMatch>>
{
}

/// <summary>Produces transcript segments and optional word-level timing.</summary>
public interface ITranscriptionWorker : IVoiceFoundryWorker<TranscriptionArguments, IReadOnlyList<TranscriptSegment>>
{
}

/// <summary>Evaluates transcript/audio segments and attaches quality flags and acceptance decisions.</summary>
public interface IQualityWorker : IVoiceFoundryWorker<QualityArguments, IReadOnlyList<VoiceSegment>>
{
}

/// <summary>Persists or applies human review decisions to quality-checked segments.</summary>
public interface IReviewWorker : IVoiceFoundryWorker<ReviewArguments, IReadOnlyList<VoiceSegment>>
{
}

/// <summary>Exports approved and authorized segments into a dataset manifest and audio artifacts.</summary>
public interface IExportWorker : IVoiceFoundryWorker<ExportArguments, ExportedDataset>
{
}
