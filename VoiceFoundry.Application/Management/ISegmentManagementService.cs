using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

/// <summary>Applies audited review, authorization, and enrollment decisions to catalog segments.</summary>
public interface ISegmentManagementService
{
    Task<SegmentPage> QueryAsync(SegmentQuery query, CancellationToken cancellationToken = default);

    Task<VoiceSegment?> GetAsync(string sourceId, string segmentId, CancellationToken cancellationToken = default);

    Task<VoiceSegment> SetReviewAsync(
        string sourceId,
        string segmentId,
        ReviewStatus status,
        string reviewer,
        string? notes,
        CancellationToken cancellationToken = default);

    Task<VoiceSegment> SetAuthorizationAsync(
        string sourceId,
        string segmentId,
        AuthorizationStatus status,
        string reviewer,
        string? reason,
        CancellationToken cancellationToken = default);

    Task<VoiceSegment> SetEnrollmentAsync(
        string sourceId,
        string segmentId,
        bool selected,
        string reviewer,
        string? notes,
        CancellationToken cancellationToken = default);

    Task<int> DeleteAsync(
        string sourceId,
        string segmentId,
        bool removeSameSource,
        CancellationToken cancellationToken = default);
}
