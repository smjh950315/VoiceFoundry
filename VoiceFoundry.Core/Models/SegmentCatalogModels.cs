namespace VoiceFoundry.Core.Models;

public enum SegmentSortField
{
    SourceId,
    StartSeconds,
    Quality,
    Review,
    Authorization,
}

public sealed record SegmentQuery
{
    public string? SourceId { get; init; }
    public string? JobId { get; init; }
    public bool ExactJobId { get; init; }
    public string? Search { get; init; }
    public ReviewStatus? ReviewStatus { get; init; }
    public AuthorizationStatus? AuthorizationStatus { get; init; }
    public bool? QualityAccepted { get; init; }
    public bool? EnrollmentSelected { get; init; }
    public SegmentSortField SortBy { get; init; } = SegmentSortField.SourceId;
    public bool Descending { get; init; }
    public int Offset { get; init; }
    public int Limit { get; init; } = 50;
}

public sealed record SegmentPage
{
    public IReadOnlyList<VoiceSegment> Items { get; init; } = Array.Empty<VoiceSegment>();
    public int TotalCount { get; init; }
    public int Offset { get; init; }
    public int Limit { get; init; }
}

public sealed record SegmentGateStatus
{
    public bool Eligible { get; init; }
    public required string Code { get; init; }
    public required string Message { get; init; }
}

public static class SegmentGateEvaluator
{
    public static VoiceSegment ClearEnrollmentWhenIneligible(VoiceSegment segment, string actor)
    {
        if (!segment.Enrollment.Selected || Evaluate(segment).Eligible)
            return segment;
        return segment with
        {
            Enrollment = new EnrollmentDecision
            {
                Selected = false,
                SelectedBy = actor,
                Notes = "Automatically cleared because an eligibility gate changed.",
                SelectedAt = DateTimeOffset.UtcNow,
            },
        };
    }

    public static SegmentGateStatus Evaluate(VoiceSegment segment)
    {
        ArgumentNullException.ThrowIfNull(segment);

        if (segment.Authorization.Status == AuthorizationStatus.Pending)
            return Blocked("authorization_pending", "Authorize first");
        if (segment.Authorization.Status == AuthorizationStatus.Rejected)
            return Blocked("authorization_rejected", "Authorization rejected");
        if (segment.Quality is null)
            return Blocked("quality_pending", "Quality first");
        if (!segment.Quality.Accepted)
            return Blocked("quality_rejected", "Quality rejected");
        if (segment.Review.Status == ReviewStatus.Pending)
            return Blocked("review_pending", "Review first");
        if (segment.Review.Status is ReviewStatus.Rejected or ReviewStatus.NeedsRevision)
            return Blocked("review_rejected", "Review rejected");
        if (segment.SpeakerMatch != true)
            return Blocked("speaker_match_required", "Speaker match required");

        return new SegmentGateStatus { Eligible = true, Code = "eligible", Message = "Eligible" };
    }

    private static SegmentGateStatus Blocked(string code, string message) => new()
    {
        Eligible = false,
        Code = code,
        Message = message,
    };
}
