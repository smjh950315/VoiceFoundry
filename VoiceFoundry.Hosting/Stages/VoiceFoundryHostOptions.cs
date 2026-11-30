using System.Text.Json;

namespace VoiceFoundry.Hosting.Stages;

/// <summary>Host-owned configuration for development and provider adapter selection.</summary>
public sealed record VoiceFoundryHostOptions
{
    public string SeparationBackend { get; init; } = "cyh_ort";
    public string VadBackend { get; init; } = "energy";
    public double VadThreshold { get; init; } = 0.05;
    public int VadMinimumSpeechDurationMilliseconds { get; init; } = 250;
    public int VadMinimumSilenceDurationMilliseconds { get; init; } = 150;
    public PythonBackendOptions DemucsPython { get; init; } = new();
    public PythonBackendOptions SileroVadPython { get; init; } = new();
    public string DiarizationBackend { get; init; } = "single_speaker";
    public string DiarizationModel { get; init; } = "development.single_speaker";
    public double DiarizationEmbeddingDistanceThreshold { get; init; } = 0.7046;
    public string? DiarizationWriteEmbeddingCachePath { get; init; }
    public string? DiarizationReplayEmbeddingCachePath { get; init; }
    public string? DiarizationClusterAssignmentsPath { get; init; }
    public int? ExpectedSpeakerCount { get; init; } = 1;
    public int? MinimumSpeakerCount { get; init; } = 1;
    public int? MaximumSpeakerCount { get; init; } = 1;
    public double SpeakerIdentificationThreshold { get; init; } = 0.25;
    public string SpeakerIdentificationScoringMode { get; init; } = "turn";
    public double SpeakerIdentificationMinimumScoringDurationSeconds { get; init; } = 1.0;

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
        var options = await JsonSerializer.DeserializeAsync<VoiceFoundryHostOptions>(stream, cancellationToken: cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("The VoiceFoundry host configuration file is empty.");
        options.Validate();
        return options;
    }

    private void Validate()
    {
        if (VadThreshold is < 0 or > 1)
            throw new InvalidDataException("VAD threshold must be between 0 and 1.");
        if (VadMinimumSpeechDurationMilliseconds < 0 || VadMinimumSilenceDurationMilliseconds < 0)
            throw new InvalidDataException("VAD duration settings cannot be negative.");
        if (DiarizationEmbeddingDistanceThreshold is <= 0 or >= 2)
            throw new InvalidDataException("Diarization embedding-distance threshold must be greater than 0 and less than 2.");
        if (!string.IsNullOrWhiteSpace(DiarizationWriteEmbeddingCachePath) &&
            !string.IsNullOrWhiteSpace(DiarizationReplayEmbeddingCachePath))
        {
            throw new InvalidDataException("Diarization cache capture and replay cannot be enabled together.");
        }
        if (!string.IsNullOrWhiteSpace(DiarizationClusterAssignmentsPath) &&
            string.IsNullOrWhiteSpace(DiarizationReplayEmbeddingCachePath))
        {
            throw new InvalidDataException("Diarization cluster assignments require an explicit replay cache path.");
        }
        if (SpeakerIdentificationThreshold is < -1 or > 1)
            throw new InvalidDataException("Speaker-identification threshold must be between -1 and 1.");
        if (!string.Equals(SpeakerIdentificationScoringMode, "turn", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(SpeakerIdentificationScoringMode, "cluster_mean", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Speaker-identification scoring mode must be 'turn' or 'cluster_mean'.");
        }
        if (SpeakerIdentificationMinimumScoringDurationSeconds <= 0 ||
            double.IsNaN(SpeakerIdentificationMinimumScoringDurationSeconds) ||
            double.IsInfinity(SpeakerIdentificationMinimumScoringDurationSeconds))
        {
            throw new InvalidDataException("Speaker-identification minimum scoring duration must be finite and greater than zero.");
        }
        if (ExpectedSpeakerCount is <= 0 || MinimumSpeakerCount is <= 0 || MaximumSpeakerCount is <= 0)
            throw new InvalidDataException("Configured speaker counts must be positive when specified.");
        if (MinimumSpeakerCount is { } minimum && MaximumSpeakerCount is { } maximum && minimum > maximum)
            throw new InvalidDataException("Minimum speaker count cannot exceed maximum speaker count.");
        if (ExpectedSpeakerCount is { } expected &&
            (MinimumSpeakerCount is { } expectedMinimum && expected < expectedMinimum ||
             MaximumSpeakerCount is { } expectedMaximum && expected > expectedMaximum))
        {
            throw new InvalidDataException("Expected speaker count must be inside the configured minimum/maximum range.");
        }
    }
}
