using VoiceFoundry.OrtAdapter;
using VoiceFoundry.OrtAdapter.Implementation.Cyh;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Data.Sqlite;
using VoiceFoundry.Hosting.Configuration;
using VoiceFoundry.Hosting.Pipeline;
using VoiceFoundry.Hosting.Uploads;

namespace VoiceFoundry.Hosting;

/// <summary>Registers shared VoiceFoundry management services for executable hosts.</summary>
public static class VoiceFoundryHostingExtensions
{
    public static IServiceCollection AddVoiceFoundryManagement(
        this IServiceCollection services,
        IConfiguration configuration) =>
        services.AddVoiceFoundryManagement(ResolvedVoiceFoundryConfiguration.Resolve(configuration));

    /// <summary>Registers services from one configuration snapshot shared by host composition and Hosting.</summary>
    public static IServiceCollection AddVoiceFoundryManagement(
        this IServiceCollection services,
        ResolvedVoiceFoundryConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var pipeline = configuration.Pipeline;

        services.AddSingleton<ISourceCatalog>(_ => new SqliteSourceCatalog(configuration.DatabasePath));
        services.AddSingleton<IDatasetCatalog>(_ => new SqliteDatasetCatalog(configuration.DatabasePath));
        services.AddSingleton<ISegmentCatalog>(_ => new SqliteSegmentCatalog(configuration.DatabasePath));
        services.AddSingleton<IAudioExtractionCatalog>(_ => new SqliteAudioExtractionCatalog(configuration.DatabasePath));
        services.AddSingleton<IAudioSeparationCatalog>(_ => new SqliteAudioSeparationCatalog(configuration.DatabasePath));
        services.AddSingleton<ISpeechIntervalCatalog>(_ => new SqliteSpeechIntervalCatalog(configuration.DatabasePath));
        services.AddSingleton<ISpeakerTurnCatalog>(_ => new SqliteSpeakerTurnCatalog(configuration.DatabasePath));
        services.AddSingleton<ISpeakerMatchCatalog>(_ => new SqliteSpeakerMatchCatalog(configuration.DatabasePath));
        services.AddSingleton<ITranscriptCatalog>(_ => new SqliteTranscriptCatalog(configuration.DatabasePath));
        services.AddSingleton<IWordAlignmentCatalog>(_ => new SqliteWordAlignmentCatalog(configuration.DatabasePath));
        services.AddSingleton<IQualityAssessmentCatalog>(_ => new SqliteQualityAssessmentCatalog(configuration.DatabasePath));
        services.AddSingleton<IPipelineJobCatalog>(_ => new SqlitePipelineJobCatalog(configuration.DatabasePath));
        services.AddSingleton<IManagementQueryService, ManagementQueryService>();
        services.AddSingleton<ISourceManagementService, SourceManagementService>();
        services.AddSingleton<ISegmentManagementService, SegmentManagementService>();
        services.AddScoped<IDatasetExportService, DatasetExportService>();
        services.AddSingleton(configuration.Upload);
        services.AddSingleton<ISourceUploadService, LocalSourceUploadService>();
        services.AddSingleton(new VoiceFoundryDatabaseOptions(configuration.DatabasePath));
        services.AddSingleton(configuration.DatasetExport);
        services.AddSingleton(configuration.Validation);
        services.AddSingleton<IPipelineReadinessService, PipelineReadinessService>();
        services.AddDefaultOnnxSessionFactory(configuration.OnnxSessionPolicy);
        services.AddSingleton(configuration.DiarizationProfiles);
        services.AddSingleton(pipeline);
        services.AddSingleton<PipelineJobDiarizationConfigurationFactory>();
        services.TryAddSingleton<IDiarizationExecutionProfileReadinessService, DeploymentDiarizationExecutionProfileReadinessService>();
        services.TryAddScoped<IJobDiarizationWorkerFactory, DeploymentDiarizationWorkerFactory>();
        services.AddSingleton<AvailablePipelineExecutor>();
        services.AddSingleton<PipelineJobManager>();
        services.AddSingleton<IPipelineJobService>(provider => provider.GetRequiredService<PipelineJobManager>());
        services.AddHostedService(provider => provider.GetRequiredService<PipelineJobManager>());
        return services;
    }

    internal static void AddDefaultOnnxSessionFactory(this IServiceCollection services, OnnxSessionPolicy? policy)
    {
        if (policy is not null)
            services.TryAddSingleton(policy);
        services.TryAddSingleton<IOnnxSessionFactory>(provider =>
            CyhOrtSessionFactory.ForPolicy(provider.GetService<OnnxSessionPolicy>() ?? OnnxSessionPolicy.CpuOnly));
    }
}
