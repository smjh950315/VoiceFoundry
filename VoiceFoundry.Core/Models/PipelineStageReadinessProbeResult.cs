namespace VoiceFoundry.Core.Models;

/// <summary>Provider-owned validation of one configured processing stage.</summary>
public sealed record PipelineStageReadinessProbeResult(bool Ready, string Message);
