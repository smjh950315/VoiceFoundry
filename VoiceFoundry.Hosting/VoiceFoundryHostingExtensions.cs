using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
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

        services.AddSingleton<ISourceCatalog>(_ => new SqliteSourceCatalog(databasePath));
        services.AddSingleton<IDatasetCatalog>(_ => new SqliteDatasetCatalog(databasePath));
        services.AddSingleton<IAudioExtractionCatalog>(_ => new SqliteAudioExtractionCatalog(databasePath));
        services.AddSingleton<ISpeechIntervalCatalog>(_ => new SqliteSpeechIntervalCatalog(databasePath));
        services.AddSingleton<ISpeakerTurnCatalog>(_ => new SqliteSpeakerTurnCatalog(databasePath));
        services.AddSingleton<IPipelineJobCatalog>(_ => new SqlitePipelineJobCatalog(databasePath));
        services.AddSingleton<IManagementQueryService, ManagementQueryService>();
        services.AddSingleton(new VoiceFoundryUploadOptions(uploadPath, maxUploadBytes));
        services.AddSingleton<ISourceUploadService, LocalSourceUploadService>();
        services.AddSingleton(new VoiceFoundryDatabaseOptions(databasePath));
        var vadBackend = configuration["VoiceFoundry:Processing:VadBackend"] ?? "energy";
        var vadSampleRate = ParsePositiveInt(
            configuration["VoiceFoundry:Processing:VadSampleRate"],
            string.Equals(vadBackend, "silero_python", StringComparison.OrdinalIgnoreCase) ? 16_000 : 44_100,
            "VAD sample rate");
        var vadThreshold = ParseDouble(
            configuration["VoiceFoundry:Processing:VadThreshold"],
            0.02,
            "VAD threshold");
        services.AddSingleton(new VoiceFoundryPipelineOptions(pipelineOutputPath)
        {
            VadBackend = vadBackend,
            VadSampleRate = vadSampleRate,
            VadThreshold = vadThreshold,
        });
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

    private static double ParseDouble(string? value, double defaultValue, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            return defaultValue;
        if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed) || parsed is < 0 or > 1)
            throw new InvalidOperationException($"{name} must be a number between 0 and 1.");
        return parsed;
    }
}
