using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Data.Sqlite;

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
        services.AddSingleton<ISourceCatalog>(_ => new SqliteSourceCatalog(databasePath));
        services.AddSingleton<IDatasetCatalog>(_ => new SqliteDatasetCatalog(databasePath));
        services.AddSingleton<IManagementQueryService, ManagementQueryService>();
        services.AddSingleton(new VoiceFoundryDatabaseOptions(databasePath));
        return services;
    }
}
