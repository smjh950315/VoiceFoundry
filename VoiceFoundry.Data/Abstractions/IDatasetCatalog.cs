using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Abstractions;

/// <summary>Stores and retrieves exported dataset manifests.</summary>
public interface IDatasetCatalog
{
    /// <summary>Gets one exported dataset by its manifest path.</summary>
    Task<ExportedDataset?> GetAsync(
        string manifestPath,
        CancellationToken cancellationToken = default);

    /// <summary>Lists all exported dataset manifests.</summary>
    Task<IReadOnlyList<ExportedDataset>> ListAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Creates or updates an exported dataset record.</summary>
    Task UpsertAsync(
        ExportedDataset dataset,
        CancellationToken cancellationToken = default);
}
