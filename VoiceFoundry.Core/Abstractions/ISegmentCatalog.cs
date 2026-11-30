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

    /// <summary>Applies an edit to the latest stored segment under a write transaction.</summary>
    Task<VoiceSegment> UpdateAsync(
        string sourceId,
        string segmentId,
        Func<VoiceSegment, VoiceSegment> update,
        CancellationToken cancellationToken = default);

    /// <summary>Removes one segment identified by its source and segment identifiers.</summary>
    Task<bool> DeleteAsync(
        string sourceId,
        string segmentId,
        CancellationToken cancellationToken = default);

    /// <summary>Removes every segment belonging to one source.</summary>
    Task<int> DeleteBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default);
}
