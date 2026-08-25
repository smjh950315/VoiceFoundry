namespace VoiceFoundry.Hosting;

/// <summary>Resolved settings for the Web-managed runnable pipeline profile.</summary>
public sealed record VoiceFoundryPipelineOptions(string OutputRoot)
{
    public string VadBackend { get; init; } = "energy";
    public int VadSampleRate { get; init; } = 44_100;
    public double VadThreshold { get; init; } = 0.02;
}
