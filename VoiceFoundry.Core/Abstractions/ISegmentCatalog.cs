using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Core.Abstractions;

/// <summary>Stores and retrieves extracted voice segments and their review state.</summary>
public interface ISegmentCatalog
{
    /// <summary>Gets one segment by source and segment identifier.</summary>
    Task<VoiceSegment?> GetAsync(
        string sourceId,
        string segmentId,
        CancellationToken cancellationToken = default);

    /// <summary>Lists segments belonging to one source.</summary>
    Task<IReadOnlyList<VoiceSegment>> ListBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default);

    /// <summary>Queries segments with storage-side filtering, allowlisted sorting, and paging.</summary>
    Task<SegmentPage> QueryAsync(
        SegmentQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>Creates or updates a segment.</summary>
    Task UpsertAsync(
        VoiceSegment segment,
        CancellationToken cancellationToken = default);
}
