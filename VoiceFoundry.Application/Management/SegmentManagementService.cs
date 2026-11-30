using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Application.Management;

public sealed class SegmentManagementService : ISegmentManagementService
{
    private readonly ISegmentCatalog _segments;

    public SegmentManagementService(ISegmentCatalog segments)
    {
        _segments = segments;
    }

    public Task<SegmentPage> QueryAsync(SegmentQuery query, CancellationToken cancellationToken = default) =>
        _segments.QueryAsync(query, cancellationToken);

    public Task<VoiceSegment?> GetAsync(string sourceId, string segmentId, CancellationToken cancellationToken = default) =>
        _segments.GetAsync(sourceId, segmentId, cancellationToken);

    public Task<VoiceSegment> SetReviewAsync(
        string sourceId,
        string segmentId,
        ReviewStatus status,
        string reviewer,
        string? notes,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown review status.");
        var actor = RequireActor(reviewer);
        var review = new ReviewDecision
        {
            Status = status,
            Reviewer = actor,
            Notes = NormalizeText(notes, 2_000),
            ReviewedAt = DateTimeOffset.UtcNow,
        };
        return _segments.UpdateAsync(sourceId, segmentId, segment =>
            SegmentGateEvaluator.ClearEnrollmentWhenIneligible(segment with { Review = review }, actor), cancellationToken);
    }

    public Task<VoiceSegment> SetAuthorizationAsync(
        string sourceId,
        string segmentId,
        AuthorizationStatus status,
        string reviewer,
        string? reason,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown authorization status.");
        var actor = RequireActor(reviewer);
        var authorization = new AuthorizationDecision
        {
            Status = status,
            Reviewer = actor,
            Reason = NormalizeText(reason, 2_000),
            DecidedAt = DateTimeOffset.UtcNow,
        };
        return _segments.UpdateAsync(sourceId, segmentId, segment =>
            SegmentGateEvaluator.ClearEnrollmentWhenIneligible(segment with { Authorization = authorization }, actor), cancellationToken);
    }

    public Task<VoiceSegment> SetEnrollmentAsync(
        string sourceId,
        string segmentId,
        bool selected,
        string reviewer,
        string? notes,
        CancellationToken cancellationToken = default)
    {
        var actor = RequireActor(reviewer);
        var enrollment = new EnrollmentDecision
        {
            Selected = selected,
            SelectedBy = actor,
            Notes = NormalizeText(notes, 2_000),
            SelectedAt = DateTimeOffset.UtcNow,
        };
        return _segments.UpdateAsync(sourceId, segmentId, segment =>
        {
            if (selected)
            {
                var gate = SegmentGateEvaluator.Evaluate(segment);
                if (!gate.Eligible)
                    throw new InvalidOperationException(gate.Message);
            }
            return segment with { Enrollment = enrollment };
        }, cancellationToken);
    }

    public async Task<int> DeleteAsync(
        string sourceId,
        string segmentId,
        bool removeSameSource,
        CancellationToken cancellationToken = default)
    {
        await RequireSegmentAsync(sourceId, segmentId, cancellationToken).ConfigureAwait(false);
        if (removeSameSource)
            return await _segments.DeleteBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false);

        return await _segments.DeleteAsync(sourceId, segmentId, cancellationToken).ConfigureAwait(false) ? 1 : 0;
    }

    private async Task<VoiceSegment> RequireSegmentAsync(string sourceId, string segmentId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(segmentId);
        return await _segments.GetAsync(sourceId, segmentId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Segment '{segmentId}' was not found for source '{sourceId}'.");
    }

    private static string RequireActor(string actor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        var normalized = actor.Trim();
        if (normalized.Length > 200)
            throw new ArgumentException("Reviewer identity cannot exceed 200 characters.", nameof(actor));
        return normalized;
    }

    private static string? NormalizeText(string? value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var normalized = value.Trim();
        if (normalized.Length > maximumLength)
            throw new ArgumentException($"Decision notes cannot exceed {maximumLength} characters.", nameof(value));
        return normalized;
    }
}
