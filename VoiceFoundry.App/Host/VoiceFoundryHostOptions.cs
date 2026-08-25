using System.Text.Json;

namespace VoiceFoundry.App.Host;

/// <summary>Host-owned configuration for development and provider adapter selection.</summary>
public sealed record VoiceFoundryHostOptions
{
    public string SeparationBackend { get; init; } = "cyh_ort";
    public string VadBackend { get; init; } = "energy";
    public PythonBackendOptions DemucsPython { get; init; } = new();
    public PythonBackendOptions SileroVadPython { get; init; } = new();
    public string DiarizationBackend { get; init; } = "single_speaker";
    public string DiarizationModel { get; init; } = "development.single_speaker";
    public int? ExpectedSpeakerCount { get; init; } = 1;
    public int? MinimumSpeakerCount { get; init; } = 1;
    public int? MaximumSpeakerCount { get; init; } = 1;

    public static async Task<VoiceFoundryHostOptions> LoadAsync(
        string? configurationPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(configurationPath))
            return new VoiceFoundryHostOptions();

        var path = Path.GetFullPath(configurationPath);
        if (!File.Exists(path))
            throw new FileNotFoundException("The VoiceFoundry host configuration file was not found.", path);

        await using var stream = File.OpenRead(path);
        var options = await JsonSerializer.DeserializeAsync<VoiceFoundryHostOptions>(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        return options ?? throw new InvalidDataException("The VoiceFoundry host configuration file is empty.");
    }
}
