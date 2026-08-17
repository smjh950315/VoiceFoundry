namespace VoiceFoundry.Core.Abstration;

/// <summary>Legacy alias for the misspelled audio extractor interface.</summary>
[Obsolete("Use IAudioExtractor; this name preserves the original typo for source compatibility.")]
public interface IAudioExtrator : IVoiceFoundryWorker
{
}
