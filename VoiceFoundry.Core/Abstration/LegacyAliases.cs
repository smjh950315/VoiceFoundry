namespace VoiceFoundry.Core.Abstration;

/// <summary>Legacy parameterless worker boundary retained for the original prototype API.</summary>
[Obsolete("Use the typed worker contracts in VoiceFoundry.Core.Abstractions instead.")]
public interface IVoiceFoundryWorker
{
    /// <summary>Runs the legacy worker without typed arguments or a structured result.</summary>
    Task RunAsync();
}

/// <summary>Legacy alias for the misspelled audio extractor interface.</summary>
[Obsolete("Use IAudioExtractor; this name preserves the original typo for source compatibility.")]
public interface IAudioExtrator : IVoiceFoundryWorker
{
}

/// <summary>Legacy alias for the VAD worker interface.</summary>
[Obsolete("Use IVadWorker; this name preserves the original acronym casing for source compatibility.")]
public interface IVADWorker : IVoiceFoundryWorker
{
}

/// <summary>Legacy alias for the vocal separator interface.</summary>
[Obsolete("Use IVocalSeparator from VoiceFoundry.Core.Abstractions.")]
public interface IVocalSeparator : IVoiceFoundryWorker
{
}

/// <summary>Legacy alias for the diarization worker interface.</summary>
[Obsolete("Use IDiarizationWorker from VoiceFoundry.Core.Abstractions.")]
public interface IDiarizationWorker : IVoiceFoundryWorker
{
}
