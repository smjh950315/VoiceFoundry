using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

/// <summary>Provides read-only management views over the VoiceFoundry catalogs.</summary>
public interface IManagementQueryService
{
    /// <summary>Loads the dashboard's source and dataset overview.</summary>
    Task<ManagementOverview> GetOverviewAsync(CancellationToken cancellationToken = default);

    /// <summary>Lists registered sources for the source catalog page.</summary>
    Task<IReadOnlyList<SourceMedia>> ListSourcesAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets one registered source by its stable identifier.</summary>
    Task<SourceMedia?> GetSourceAsync(string sourceId, CancellationToken cancellationToken = default);

    /// <summary>Lists exported dataset manifests for the dataset page.</summary>
    Task<IReadOnlyList<ExportedDataset>> ListDatasetsAsync(CancellationToken cancellationToken = default);
}
