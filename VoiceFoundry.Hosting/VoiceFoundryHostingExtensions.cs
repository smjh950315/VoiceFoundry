using CyhOrtAdapter.Native;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Data.Sqlite;
using VoiceFoundry.Hosting.Pipeline;
using VoiceFoundry.Hosting.Uploads;

namespace VoiceFoundry.Hosting;

/// <summary>Registers shared VoiceFoundry management services for executable hosts.</summary>
public static class VoiceFoundryHostingExtensions
{
    public static IServiceCollection AddVoiceFoundryManagement(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var databasePath = configuration["VoiceFoundry:DatabasePath"];
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            databasePath = Path.Combine(
                AppContext.BaseDirectory,
                "App_Data",
                "voicefoundry.db");
        }

        databasePath = Path.IsPathRooted(databasePath)
            ? Path.GetFullPath(databasePath)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, databasePath));

        var uploadPath = configuration["VoiceFoundry:UploadPath"];
        if (string.IsNullOrWhiteSpace(uploadPath))
            uploadPath = Path.Combine("App_Data", "uploads");
        uploadPath = Path.IsPathRooted(uploadPath)
            ? Path.GetFullPath(uploadPath)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, uploadPath));
        Directory.CreateDirectory(uploadPath);

        var maxUploadBytes = VoiceFoundryUploadDefaults.ResolveMaxUploadBytes(configuration);

        var pipelineOutputPath = configuration["VoiceFoundry:Pipeline:OutputPath"];
        if (string.IsNullOrWhiteSpace(pipelineOutputPath))
            pipelineOutputPath = Path.Combine("App_Data", "pipeline");
        pipelineOutputPath = Path.IsPathRooted(pipelineOutputPath)
            ? Path.GetFullPath(pipelineOutputPath)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, pipelineOutputPath));
        Directory.CreateDirectory(pipelineOutputPath);

        var datasetOutputPath = configuration["VoiceFoundry:Export:OutputPath"];
        if (string.IsNullOrWhiteSpace(datasetOutputPath))
            datasetOutputPath = Path.Combine("App_Data", "datasets");
        datasetOutputPath = Path.IsPathRooted(datasetOutputPath)
            ? Path.GetFullPath(datasetOutputPath)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, datasetOutputPath));

        services.AddSingleton<ISourceCatalog>(_ => new SqliteSourceCatalog(databasePath));
        services.AddSingleton<IDatasetCatalog>(_ => new SqliteDatasetCatalog(databasePath));
        services.AddSingleton<ISegmentCatalog>(_ => new SqliteSegmentCatalog(databasePath));
        services.AddSingleton<IAudioExtractionCatalog>(_ => new SqliteAudioExtractionCatalog(databasePath));
        services.AddSingleton<IAudioSeparationCatalog>(_ => new SqliteAudioSeparationCatalog(databasePath));
        services.AddSingleton<ISpeechIntervalCatalog>(_ => new SqliteSpeechIntervalCatalog(databasePath));
        services.AddSingleton<ISpeakerTurnCatalog>(_ => new SqliteSpeakerTurnCatalog(databasePath));
        services.AddSingleton<ISpeakerMatchCatalog>(_ => new SqliteSpeakerMatchCatalog(databasePath));
        services.AddSingleton<ITranscriptCatalog>(_ => new SqliteTranscriptCatalog(databasePath));
        services.AddSingleton<IWordAlignmentCatalog>(_ => new SqliteWordAlignmentCatalog(databasePath));
        services.AddSingleton<IQualityAssessmentCatalog>(_ => new SqliteQualityAssessmentCatalog(databasePath));
        services.AddSingleton<IPipelineJobCatalog>(_ => new SqlitePipelineJobCatalog(databasePath));
        services.AddSingleton<IManagementQueryService, ManagementQueryService>();
        services.AddSingleton<ISourceManagementService, SourceManagementService>();
        services.AddSingleton<ISegmentManagementService, SegmentManagementService>();
        services.AddScoped<IDatasetExportService, DatasetExportService>();
        services.AddSingleton(new VoiceFoundryUploadOptions(uploadPath, maxUploadBytes));
        services.AddSingleton<ISourceUploadService, LocalSourceUploadService>();
        services.AddSingleton(new VoiceFoundryDatabaseOptions(databasePath));
        services.AddSingleton(new VoiceFoundryDatasetExportOptions(datasetOutputPath));
        services.AddSingleton(new VoiceFoundryValidationOptions(
            ResolveOptionalPath(configuration["VoiceFoundry:Validation:LatestM7ReportPath"])));
        services.AddSingleton<IPipelineReadinessService, PipelineReadinessService>();
        var onnxSessionPolicy = OnnxSessionPolicy.Parse(
            key => configuration[key],
            OnnxSessionProfiles.All);
        services.AddSingleton(onnxSessionPolicy);
        services.AddSingleton<IOnnxSessionFactory>(new ConfiguredOnnxSessionFactory(onnxSessionPolicy));
        services.AddSingleton(DiarizationExecutionProfileCatalog.Create(configuration, onnxSessionPolicy));
        var vadBackend = configuration["VoiceFoundry:Processing:VadBackend"] ?? "energy";
        var vadSampleRate = ParsePositiveInt(
            configuration["VoiceFoundry:Processing:VadSampleRate"],
            string.Equals(vadBackend, "silero_python", StringComparison.OrdinalIgnoreCase) ? 16_000 : 44_100,
            "VAD sample rate");
        var vadThreshold = ParseDouble(
            configuration["VoiceFoundry:Processing:VadThreshold"],
            0.02,
            "VAD threshold");
        var maximumAutomaticStage = ParseStage(
            configuration["VoiceFoundry:Pipeline:MaximumAutomaticStage"],
            PipelineStage.Diarize);
        var enableSeparation = ParseBool(configuration["VoiceFoundry:Processing:EnableSeparation"], false);
        var diarizationBackend = configuration["VoiceFoundry:Processing:DiarizationBackend"] ?? "single_speaker";
        var defaultSpeakerCount = string.Equals(diarizationBackend, "single_speaker", StringComparison.OrdinalIgnoreCase) ? 1 : (int?)null;
        var diarizationEmbeddingDistanceThreshold = ParseDouble(
            configuration["VoiceFoundry:Processing:Diarization:EmbeddingDistanceThreshold"],
            0.7046,
            "Diarization embedding-distance threshold",
            0,
            2);
        if (diarizationEmbeddingDistanceThreshold is <= 0 or >= 2)
            throw new InvalidOperationException("Diarization embedding-distance threshold must be greater than 0 and less than 2.");
        services.AddSingleton(new VoiceFoundryPipelineOptions(pipelineOutputPath)
        {
            OnnxSessionPolicy = onnxSessionPolicy,
            MaximumAutomaticStage = maximumAutomaticStage,
            EnableSeparation = enableSeparation,
            SeparationBackend = configuration["VoiceFoundry:Processing:SeparationBackend"] ?? "cyh_ort",
            SeparationModelPath = ResolveOptionalPath(configuration["VoiceFoundry:Processing:Separation:ModelPath"]),
            SeparationExecutablePath = ResolveOptionalPath(configuration["VoiceFoundry:Processing:Separation:ExecutablePath"]),
            SeparationWorkingDirectory = ResolveOptionalPath(configuration["VoiceFoundry:Processing:Separation:WorkingDirectory"]),
            SeparationTimeoutSeconds = ParsePositiveInt(configuration["VoiceFoundry:Processing:Separation:TimeoutSeconds"], 7200, "Separation timeout"),
            SeparationTarget = configuration["VoiceFoundry:Processing:Separation:Target"] ?? "vocals",
            VadBackend = vadBackend,
            VadSampleRate = vadSampleRate,
            VadThreshold = vadThreshold,
            VadExecutablePath = ResolveOptionalPath(configuration["VoiceFoundry:Processing:SileroVadPython:ExecutablePath"]),
            DiarizationBackend = diarizationBackend,
            DiarizationSegmentationModelPath = ResolveOptionalPath(configuration["VoiceFoundry:Processing:Diarization:SegmentationModelPath"]),
            DiarizationEmbeddingModelPath = ResolveOptionalPath(configuration["VoiceFoundry:Processing:Diarization:EmbeddingModelPath"]),
            DiarizationEmbeddingDistanceThreshold = diarizationEmbeddingDistanceThreshold,
            ExpectedSpeakerCount = ParseNullablePositiveInt(configuration["VoiceFoundry:Processing:Diarization:ExpectedSpeakerCount"]) ?? defaultSpeakerCount,
            MinimumSpeakerCount = ParseNullablePositiveInt(configuration["VoiceFoundry:Processing:Diarization:MinimumSpeakerCount"]) ?? defaultSpeakerCount,
            MaximumSpeakerCount = ParseNullablePositiveInt(configuration["VoiceFoundry:Processing:Diarization:MaximumSpeakerCount"]) ?? defaultSpeakerCount,
            SpeakerIdentificationModelPath = ResolveOptionalPath(configuration["VoiceFoundry:Processing:SpeakerIdentification:ModelPath"]),
            EnrollmentAudioPaths = configuration.GetSection("VoiceFoundry:Processing:SpeakerIdentification:EnrollmentAudioPaths")
                .GetChildren().Select(value => ResolveOptionalPath(value.Value)).OfType<string>().ToArray(),
            TargetSpeaker = configuration["VoiceFoundry:Processing:SpeakerIdentification:TargetSpeaker"],
            SpeakerIdentificationThreshold = ParseDouble(configuration["VoiceFoundry:Processing:SpeakerIdentification:Threshold"], 0.25, "Speaker-identification threshold", -1, 1),
            TranscriptionModelPath = ResolveOptionalPath(configuration["VoiceFoundry:Processing:Transcription:ModelPath"]),
            TranscriptionLanguage = configuration["VoiceFoundry:Processing:Transcription:Language"] ?? "en",
            TranscriptionBatchSize = ParsePositiveInt(configuration["VoiceFoundry:Processing:Transcription:BatchSize"], 4, "Transcription batch size"),
            TranscriptionMaxTokens = ParsePositiveInt(configuration["VoiceFoundry:Processing:Transcription:MaxTokens"], 128, "Transcription maximum tokens"),
            TranscriptionCheckpointDirectory = ResolveOptionalPath(configuration["VoiceFoundry:Processing:Transcription:CheckpointDirectory"])
                ?? Path.Combine(pipelineOutputPath, ".checkpoints", "transcription"),
            AlignmentBackend = configuration["VoiceFoundry:Processing:Alignment:Backend"] ?? "proportional",
            QualityMinimumDurationSeconds = ParseDouble(configuration["VoiceFoundry:Processing:Quality:MinimumDurationSeconds"], 0.5, "Quality minimum duration", 0, double.MaxValue),
            QualityMaximumDurationSeconds = ParseDouble(configuration["VoiceFoundry:Processing:Quality:MaximumDurationSeconds"], 20, "Quality maximum duration", 0, double.MaxValue),
            QualityMinimumSnrDb = ParseNullableDouble(configuration["VoiceFoundry:Processing:Quality:MinimumSnrDb"], "Quality minimum SNR"),
            QualityRequireTranscript = ParseBool(configuration["VoiceFoundry:Processing:Quality:RequireTranscript"], true),
            QualityRejectOverlap = ParseBool(configuration["VoiceFoundry:Processing:Quality:RejectOverlap"], true),
            QualityRequireSpeakerMatch = ParseBool(configuration["VoiceFoundry:Processing:Quality:RequireSpeakerMatch"], true),
        });
        services.AddSingleton<PipelineJobDiarizationConfigurationFactory>();
        services.TryAddSingleton<IDiarizationExecutionProfileReadinessService, DeploymentDiarizationExecutionProfileReadinessService>();
        services.TryAddScoped<IJobDiarizationWorkerFactory, DeploymentDiarizationWorkerFactory>();
        services.AddSingleton<AvailablePipelineExecutor>();
        services.AddSingleton<PipelineJobManager>();
        services.AddSingleton<IPipelineJobService>(provider => provider.GetRequiredService<PipelineJobManager>());
        services.AddHostedService(provider => provider.GetRequiredService<PipelineJobManager>());
        return services;
    }

    private static int ParsePositiveInt(string? value, int defaultValue, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!int.TryParse(value, out var parsed) || parsed <= 0)
            throw new InvalidOperationException($"{name} must be a positive integer.");
        return parsed;
    }

    private static double ParseDouble(string? value, double defaultValue, string name, double minimum = 0, double maximum = 1)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) || parsed < minimum || parsed > maximum)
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

    private static PipelineStage ParseStage(string? value, PipelineStage defaultValue)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!Enum.TryParse<PipelineStage>(value, ignoreCase: true, out var parsed) || parsed > PipelineStage.Quality)
            throw new InvalidOperationException($"Automatic pipeline stage '{value}' must be between Extract and Quality.");
        return parsed;
    }

    private static string? ResolveOptionalPath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null :
        Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, path));
}
