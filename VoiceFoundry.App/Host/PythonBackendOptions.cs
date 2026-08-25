namespace VoiceFoundry.App.Host;

/// <summary>App-owned deployment settings for one packaged Python backend.</summary>
public sealed record PythonBackendOptions
{
    public string? ExecutablePath { get; init; }
    public string? WorkingDirectory { get; init; }
    public int TimeoutSeconds { get; init; } = 1800;
}
