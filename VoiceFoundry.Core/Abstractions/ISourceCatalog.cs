using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Stores and retrieves source media metadata for pipeline runs.</summary>
public interface ISourceCatalog
{
    /// <summary>Gets one source by its stable identifier.</summary>
    Task<SourceMedia?> GetAsync(
        string sourceId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists all known sources in catalog order.</summary>
    Task<IReadOnlyList<SourceMedia>> ListAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Creates or updates source metadata.</summary>
    Task UpsertAsync(
        SourceMedia source,
        CancellationToken cancellationToken = default);

    /// <summary>Removes one source and optionally its related segments and processing metadata.</summary>
    Task<SourceDeletionResult> DeleteAsync(
        string sourceId,
        bool removeRelatedData,
        CancellationToken cancellationToken = default);
}
