using VoiceFoundry.OrtAdapter;
using Microsoft.Extensions.Configuration;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting.Pipeline;

namespace VoiceFoundry.Hosting.Configuration;

/// <summary>
/// Immutable, validated configuration shared by every VoiceFoundry host.
/// New structured keys are preferred; legacy keys remain readable during migration.
/// </summary>
public sealed record ResolvedVoiceFoundryConfiguration
{
    private const string Root = "VoiceFoundry";

    public required string DatabasePath { get; init; }
    public required VoiceFoundryUploadOptions Upload { get; init; }
    public required VoiceFoundryDatasetExportOptions DatasetExport { get; init; }
    public required VoiceFoundryValidationOptions Validation { get; init; }
    public required VoiceFoundryPipelineOptions Pipeline { get; init; }
    public required OnnxSessionPolicy OnnxSessionPolicy { get; init; }
    public required DiarizationExecutionProfileCatalog DiarizationProfiles { get; init; }
    public required IReadOnlyDictionary<string, OnnxExecutionProviderOptions> ExecutionPresets { get; init; }

    public static ResolvedVoiceFoundryConfiguration Resolve(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var databasePath = ResolvePath(Value(configuration,
            $"{Root}:Storage:DatabasePath", $"{Root}:DatabasePath") ?? Path.Combine("App_Data", "voicefoundry.db"));
        var uploadPath = ResolvePath(Value(configuration,
            $"{Root}:Storage:UploadPath", $"{Root}:UploadPath") ?? Path.Combine("App_Data", "uploads"));
        var pipelineOutputPath = ResolvePath(Value(configuration,
            $"{Root}:Storage:PipelineOutputPath", $"{Root}:Pipeline:OutputPath") ?? Path.Combine("App_Data", "pipeline"));
        var datasetOutputPath = ResolvePath(Value(configuration,
            $"{Root}:Storage:DatasetOutputPath", $"{Root}:Export:OutputPath") ?? Path.Combine("App_Data", "datasets"));

        var maxUploadBytes = ParsePositiveLong(Value(configuration,
            $"{Root}:Web:MaxUploadBytes", $"{Root}:MaxUploadBytes"),
            VoiceFoundryUploadDefaults.MaxUploadBytes,
            "VoiceFoundry:Web:MaxUploadBytes");

        Directory.CreateDirectory(uploadPath);
        Directory.CreateDirectory(pipelineOutputPath);

        var (onnxPolicy, executionPresets) = ResolveExecution(configuration);
        var stages = $"{Root}:Pipeline:Stages";
        var legacy = $"{Root}:Processing";
        var vadBackend = Value(configuration, $"{stages}:Vad:Backend", $"{legacy}:VadBackend")?.Trim() ?? "energy";
        var diarizationBackend = Value(configuration, $"{stages}:Diarization:Backend", $"{legacy}:DiarizationBackend")?.Trim() ?? "single_speaker";
        var defaultSpeakerCount = string.Equals(diarizationBackend, "single_speaker", StringComparison.OrdinalIgnoreCase) ? 1 : (int?)null;
        var embeddingThreshold = ParseDouble(Value(configuration,
            $"{stages}:Diarization:EmbeddingDistanceThreshold",
            $"{legacy}:Diarization:EmbeddingDistanceThreshold"),
            0.7046,
            "Diarization embedding-distance threshold",
            0,
            2);
        if (embeddingThreshold is <= 0 or >= 2)
            throw new InvalidOperationException("Diarization embedding-distance threshold must be greater than 0 and less than 2.");

        var minimumSpeakerCount = ParseNullablePositiveInt(Value(configuration,
            $"{stages}:Diarization:SpeakerCount:Minimum",
            $"{legacy}:Diarization:MinimumSpeakerCount"));
        var expectedSpeakerCount = ParseNullablePositiveInt(Value(configuration,
            $"{stages}:Diarization:SpeakerCount:Expected",
            $"{legacy}:Diarization:ExpectedSpeakerCount"));
        var maximumSpeakerCount = ParseNullablePositiveInt(Value(configuration,
            $"{stages}:Diarization:SpeakerCount:Maximum",
            $"{legacy}:Diarization:MaximumSpeakerCount"));
        ValidateSpeakerCounts(minimumSpeakerCount, expectedSpeakerCount, maximumSpeakerCount);

        var pipeline = new VoiceFoundryPipelineOptions(pipelineOutputPath)
        {
            OnnxSessionPolicy = onnxPolicy,
            MaximumAutomaticStage = ParseStage(configuration[$"{Root}:Pipeline:MaximumAutomaticStage"], PipelineStage.Diarize),
            EnableSeparation = ParseBool(Value(configuration,
                $"{stages}:Separation:Enabled", $"{legacy}:EnableSeparation"), false),
            SeparationBackend = Value(configuration,
                $"{stages}:Separation:Backend", $"{legacy}:SeparationBackend")?.Trim() ?? "cyh_ort",
            SeparationModelPath = ResolveOptionalPath(Value(configuration,
                $"{stages}:Separation:ModelPath", $"{legacy}:Separation:ModelPath")),
            SeparationExecutablePath = ResolveOptionalPath(Value(configuration,
                $"{stages}:Separation:Python:ExecutablePath", $"{legacy}:Separation:ExecutablePath")),
            SeparationWorkingDirectory = ResolveOptionalPath(Value(configuration,
                $"{stages}:Separation:Python:WorkingDirectory", $"{legacy}:Separation:WorkingDirectory")),
            SeparationTimeoutSeconds = ParsePositiveInt(Value(configuration,
                $"{stages}:Separation:Python:TimeoutSeconds", $"{legacy}:Separation:TimeoutSeconds"), 7200, "Separation timeout"),
            SeparationTarget = Value(configuration,
                $"{stages}:Separation:Target", $"{legacy}:Separation:Target") ?? "vocals",
            VadBackend = vadBackend,
            VadSampleRate = ParsePositiveInt(Value(configuration,
                $"{stages}:Vad:SampleRate", $"{legacy}:VadSampleRate"),
                string.Equals(vadBackend, "silero_python", StringComparison.OrdinalIgnoreCase) ? 16_000 : 44_100,
                "VAD sample rate"),
            VadThreshold = ParseDouble(Value(configuration,
                $"{stages}:Vad:Energy:Threshold", $"{legacy}:VadThreshold"), 0.02, "VAD threshold"),
            VadExecutablePath = ResolveOptionalPath(Value(configuration,
                $"{stages}:Vad:SileroPython:ExecutablePath", $"{legacy}:SileroVadPython:ExecutablePath")),
            VadWorkingDirectory = ResolveOptionalPath(Value(configuration,
                $"{stages}:Vad:SileroPython:WorkingDirectory", $"{legacy}:SileroVadPython:WorkingDirectory")),
            VadTimeoutSeconds = ParsePositiveInt(Value(configuration,
                $"{stages}:Vad:SileroPython:TimeoutSeconds", $"{legacy}:SileroVadPython:TimeoutSeconds"), 1800, "Silero VAD timeout"),
            DiarizationBackend = diarizationBackend,
            DiarizationSegmentationModelPath = ResolveOptionalPath(Value(configuration,
                $"{stages}:Diarization:SegmentationModelPath", $"{legacy}:Diarization:SegmentationModelPath")),
            DiarizationEmbeddingModelPath = ResolveOptionalPath(Value(configuration,
                $"{stages}:Diarization:EmbeddingModelPath", $"{legacy}:Diarization:EmbeddingModelPath")),
            DiarizationEmbeddingDistanceThreshold = embeddingThreshold,
            ExpectedSpeakerCount = expectedSpeakerCount ?? defaultSpeakerCount,
            MinimumSpeakerCount = minimumSpeakerCount ?? defaultSpeakerCount,
            MaximumSpeakerCount = maximumSpeakerCount ?? defaultSpeakerCount,
            SpeakerIdentificationModelPath = ResolveOptionalPath(Value(configuration,
                $"{stages}:SpeakerIdentification:ModelPath", $"{legacy}:SpeakerIdentification:ModelPath")),
            EnrollmentAudioPaths = Section(configuration,
                    $"{stages}:SpeakerIdentification:EnrollmentAudioPaths",
                    $"{legacy}:SpeakerIdentification:EnrollmentAudioPaths")
                .GetChildren().Select(value => ResolveOptionalPath(value.Value)).OfType<string>().ToArray(),
            TargetSpeaker = Value(configuration,
                $"{stages}:SpeakerIdentification:TargetSpeaker", $"{legacy}:SpeakerIdentification:TargetSpeaker"),
            SpeakerIdentificationThreshold = ParseDouble(Value(configuration,
                $"{stages}:SpeakerIdentification:Threshold", $"{legacy}:SpeakerIdentification:Threshold"),
                0.25, "Speaker-identification threshold", -1, 1),
            SpeakerIdentificationScoringMode = ParseSpeakerIdentificationScoringMode(Value(configuration,
                $"{stages}:SpeakerIdentification:ScoringMode", $"{legacy}:SpeakerIdentification:ScoringMode")),
            SpeakerIdentificationMinimumScoringDurationSeconds = ParseDouble(Value(configuration,
                $"{stages}:SpeakerIdentification:MinimumScoringDurationSeconds",
                $"{legacy}:SpeakerIdentification:MinimumScoringDurationSeconds"),
                1.0, "Speaker-identification minimum scoring duration", double.Epsilon, 60),
            TranscriptionModelPath = ResolveOptionalPath(Value(configuration,
                $"{stages}:Transcription:ModelPath", $"{legacy}:Transcription:ModelPath")),
            TranscriptionLanguage = Value(configuration,
                $"{stages}:Transcription:Language", $"{legacy}:Transcription:Language") ?? "en",
            TranscriptionBatchSize = ParsePositiveInt(Value(configuration,
                $"{stages}:Transcription:BatchSize", $"{legacy}:Transcription:BatchSize"), 4, "Transcription batch size"),
            TranscriptionMaxTokens = ParsePositiveInt(Value(configuration,
                $"{stages}:Transcription:MaxTokens", $"{legacy}:Transcription:MaxTokens"), 128, "Transcription maximum tokens"),
            TranscriptionCheckpointDirectory = ResolveOptionalPath(Value(configuration,
                $"{stages}:Transcription:CheckpointDirectory", $"{legacy}:Transcription:CheckpointDirectory"))
                ?? Path.Combine(pipelineOutputPath, ".checkpoints", "transcription"),
            AlignmentBackend = Value(configuration,
                $"{stages}:Alignment:Backend", $"{legacy}:Alignment:Backend") ?? "proportional",
            QualityMinimumDurationSeconds = ParseDouble(Value(configuration,
                $"{stages}:Quality:MinimumDurationSeconds", $"{legacy}:Quality:MinimumDurationSeconds"),
                1.0, "Quality minimum duration", 0, double.MaxValue),
            QualityMaximumDurationSeconds = ParseDouble(Value(configuration,
                $"{stages}:Quality:MaximumDurationSeconds", $"{legacy}:Quality:MaximumDurationSeconds"),
                20, "Quality maximum duration", 0, double.MaxValue),
            QualityMinimumSnrDb = ParseNullableDouble(Value(configuration,
                $"{stages}:Quality:MinimumSnrDb", $"{legacy}:Quality:MinimumSnrDb"), "Quality minimum SNR"),
            QualityRequireTranscript = ParseBool(Value(configuration,
                $"{stages}:Quality:RequireTranscript", $"{legacy}:Quality:RequireTranscript"), true),
            QualityRejectOverlap = ParseBool(Value(configuration,
                $"{stages}:Quality:RejectOverlap", $"{legacy}:Quality:RejectOverlap"), true),
            QualityRequireSpeakerMatch = ParseBool(Value(configuration,
                $"{stages}:Quality:RequireSpeakerMatch", $"{legacy}:Quality:RequireSpeakerMatch"), true),
        };

        if (pipeline.QualityMaximumDurationSeconds < pipeline.QualityMinimumDurationSeconds)
            throw new InvalidOperationException("Quality maximum duration cannot be less than minimum duration.");

        return new ResolvedVoiceFoundryConfiguration
        {
            DatabasePath = databasePath,
            Upload = new VoiceFoundryUploadOptions(uploadPath, maxUploadBytes),
            DatasetExport = new VoiceFoundryDatasetExportOptions(datasetOutputPath),
            Validation = new VoiceFoundryValidationOptions(ResolveOptionalPath(configuration[$"{Root}:Validation:LatestM7ReportPath"])),
            Pipeline = pipeline,
            OnnxSessionPolicy = onnxPolicy,
            ExecutionPresets = executionPresets,
            DiarizationProfiles = DiarizationExecutionProfileCatalog.Create(configuration, onnxPolicy, executionPresets),
        };
    }

    private static (OnnxSessionPolicy Policy, IReadOnlyDictionary<string, OnnxExecutionProviderOptions> Presets)
        ResolveExecution(IConfiguration configuration)
    {
        const string execution = $"{Root}:Execution";
        var presetsSection = configuration.GetSection($"{execution}:Presets");
        var presets = new Dictionary<string, OnnxExecutionProviderOptions>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in presetsSection.GetChildren())
        {
            presets.Add(section.Key, OnnxExecutionProviderOptions.Parse(
                section["Provider"], section["Device"], $"{execution}:Presets:{section.Key}"));
        }

        var legacyOnnx = configuration.GetSection($"{Root}:Onnx");
        if (legacyOnnx.GetChildren().Any())
        {
            var legacyPolicy = OnnxSessionPolicy.Parse(key => configuration[key], OnnxSessionProfiles.All);
            presets.TryAdd("cpu", OnnxExecutionProviderOptions.Cpu);
            return (legacyPolicy, presets);
        }

        if (presets.Count == 0)
        {
            presets.Add("cpu", OnnxExecutionProviderOptions.Cpu);
            return (OnnxSessionPolicy.CpuOnly, presets);
        }

        var defaultId = configuration[$"{execution}:DefaultPreset"] ?? "cpu";
        if (!presets.TryGetValue(defaultId, out var defaultOptions))
            throw new InvalidOperationException($"ONNX default execution preset '{defaultId}' is not configured.");

        var roles = new Dictionary<string, OnnxExecutionProviderOptions>(StringComparer.OrdinalIgnoreCase);
        foreach (var role in OnnxSessionProfiles.All)
        {
            var presetId = configuration[$"{execution}:Roles:{role}"];
            if (string.IsNullOrWhiteSpace(presetId))
                continue;
            if (!presets.TryGetValue(presetId, out var options))
                throw new InvalidOperationException($"ONNX role '{role}' references unknown execution preset '{presetId}'.");
            roles.Add(role, options);
        }

        return (new OnnxSessionPolicy(defaultOptions, roles), presets);
    }

    private static string? Value(IConfiguration configuration, string preferred, string legacy) =>
        configuration[legacy] ?? configuration[preferred];

    private static IConfigurationSection Section(IConfiguration configuration, string preferred, string legacy)
    {
        var legacySection = configuration.GetSection(legacy);
        return legacySection.GetChildren().Any() ? legacySection : configuration.GetSection(preferred);
    }

    private static string ResolvePath(string path) => Path.IsPathRooted(path)
        ? Path.GetFullPath(path)
        : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));

    private static string? ResolveOptionalPath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : ResolvePath(path);

    private static int ParsePositiveInt(string? value, int defaultValue, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!int.TryParse(value, out var parsed) || parsed <= 0)
            throw new InvalidOperationException($"{name} must be a positive integer.");
        return parsed;
    }

    private static long ParsePositiveLong(string? value, long defaultValue, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!long.TryParse(value, out var parsed) || parsed <= 0)
            throw new InvalidOperationException($"{name} must be a positive integer.");
        return parsed;
    }

    private static double ParseDouble(string? value, double defaultValue, string name, double minimum = 0, double maximum = 1)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) || !double.IsFinite(parsed) || parsed < minimum || parsed > maximum)
            throw new InvalidOperationException($"{name} must be a number between {minimum} and {maximum}.");
        return parsed;
    }

    private static bool ParseBool(string? value, bool defaultValue) =>
        string.IsNullOrWhiteSpace(value) ? defaultValue :
        bool.TryParse(value, out var parsed) ? parsed :
        throw new InvalidOperationException($"'{value}' must be true or false.");

    private static int? ParseNullablePositiveInt(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!int.TryParse(value, out var parsed) || parsed <= 0)
            throw new InvalidOperationException($"'{value}' must be a positive integer.");
        return parsed;
    }

    private static double? ParseNullableDouble(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? null : ParseDouble(value, 0, name, double.MinValue, double.MaxValue);

    private static string ParseSpeakerIdentificationScoringMode(string? value)
    {
        var mode = string.IsNullOrWhiteSpace(value) ? "turn" : value.Trim().ToLowerInvariant();
        return mode is "turn" or "cluster_mean"
            ? mode
            : throw new InvalidDataException("Speaker-identification scoring mode must be 'turn' or 'cluster_mean'.");
    }

    private static PipelineStage ParseStage(string? value, PipelineStage defaultValue)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!Enum.TryParse<PipelineStage>(value, ignoreCase: true, out var parsed) || parsed > PipelineStage.Quality)
            throw new InvalidOperationException($"Automatic pipeline stage '{value}' must be between Extract and Quality.");
        return parsed;
    }

    private static void ValidateSpeakerCounts(int? minimum, int? expected, int? maximum)
    {
        if (minimum is { } min && maximum is { } max && min > max)
            throw new InvalidOperationException("Minimum speaker count cannot exceed maximum speaker count.");
        if (expected is { } value &&
            (minimum is { } lower && value < lower || maximum is { } upper && value > upper))
        {
            throw new InvalidOperationException("Expected speaker count must be inside the configured minimum/maximum range.");
        }
    }
}
