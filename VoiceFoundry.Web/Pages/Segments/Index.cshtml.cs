using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Segments;

public sealed class IndexModel : PageModel
{
    private readonly ISegmentManagementService _segments;
    private readonly IManagementQueryService _management;

    public IndexModel(ISegmentManagementService segments, IManagementQueryService management)
    {
        _segments = segments;
        _management = management;
    }

    [BindProperty(SupportsGet = true)] public string? SourceId { get; set; }
    [BindProperty(SupportsGet = true)] public string? JobId { get; set; }
    [BindProperty(SupportsGet = true)] public string? Search { get; set; }
    [BindProperty(SupportsGet = true)] public ReviewStatus? Review { get; set; }
    [BindProperty(SupportsGet = true)] public AuthorizationStatus? Authorization { get; set; }
    [BindProperty(SupportsGet = true)] public bool? QualityAccepted { get; set; }
    [BindProperty(SupportsGet = true)] public bool? EnrollmentSelected { get; set; }
    [BindProperty(SupportsGet = true)] public SegmentSortField SortBy { get; set; } = SegmentSortField.SourceId;
    [BindProperty(SupportsGet = true)] public bool Descending { get; set; }
    [BindProperty(SupportsGet = true)] public int PageNumber { get; set; } = 1;

    public SegmentPage Segments { get; private set; } = new();
    public IReadOnlySet<string> ExistingJobIds { get; private set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public int TotalPages => Math.Max(1, (int)Math.Ceiling(Segments.TotalCount / (double)Segments.Limit));
    public bool HasAdvancedFilters =>
        !string.IsNullOrWhiteSpace(SourceId) || !string.IsNullOrWhiteSpace(JobId) ||
        !string.IsNullOrWhiteSpace(Search) || Authorization is not null ||
        QualityAccepted is not null || EnrollmentSelected is not null || Descending ||
        SortBy is not (SegmentSortField.SourceId or SegmentSortField.StartSeconds);

    public bool HasJob(string? jobId) =>
        !string.IsNullOrWhiteSpace(jobId) && ExistingJobIds.Contains(jobId);

    public IDictionary<string, string> RouteValuesForPage(int pageNumber)
    {
        var values = new Dictionary<string, string>
        {
            [nameof(PageNumber)] = pageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture),
            [nameof(SortBy)] = SortBy.ToString(),
            [nameof(Descending)] = Descending.ToString(),
        };
        if (!string.IsNullOrWhiteSpace(SourceId)) values[nameof(SourceId)] = SourceId;
        if (!string.IsNullOrWhiteSpace(JobId)) values[nameof(JobId)] = JobId;
        if (!string.IsNullOrWhiteSpace(Search)) values[nameof(Search)] = Search;
        if (Review is not null) values[nameof(Review)] = Review.ToString()!;
        if (Authorization is not null) values[nameof(Authorization)] = Authorization.ToString()!;
        if (QualityAccepted is not null) values[nameof(QualityAccepted)] = QualityAccepted.Value.ToString();
        if (EnrollmentSelected is not null) values[nameof(EnrollmentSelected)] = EnrollmentSelected.Value.ToString();
        return values;
    }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        PageNumber = Math.Max(1, PageNumber);
        const int pageSize = 50;
        Segments = await _segments.QueryAsync(CreateQuery(pageSize), cancellationToken);

        if (PageNumber > TotalPages)
        {
            PageNumber = TotalPages;
            Segments = await _segments.QueryAsync(CreateQuery(pageSize), cancellationToken);
        }

        var existingJobIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var jobId in Segments.Items
                     .Select(segment => segment.PipelineRunId)
                     .Where(jobId => !string.IsNullOrWhiteSpace(jobId))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await _management.GetJobAsync(jobId!, cancellationToken) is not null)
                existingJobIds.Add(jobId!);
        }
        ExistingJobIds = existingJobIds;
    }

    public async Task<IActionResult> OnPostReviewAsync(
        string sourceId,
        string segmentId,
        ReviewStatus status,
        string? notes,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(new { error = "The review update was invalid." });

        try
        {
            var segment = await _segments.SetReviewAsync(
                sourceId,
                segmentId,
                status,
                User.Identity?.Name ?? "development",
                notes,
                cancellationToken);
            var gate = SegmentGateEvaluator.Evaluate(segment);
            return new JsonResult(new
            {
                reviewStatus = segment.Review.Status.ToString(),
                reviewNotes = segment.Review.Notes,
                gateEligible = gate.Eligible,
                gateMessage = segment.Enrollment.Selected ? "Selected" : gate.Message,
                enrollmentSelected = segment.Enrollment.Selected,
            });
        }
        catch (KeyNotFoundException exception)
        {
            return NotFound(new { error = exception.Message });
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return BadRequest(new { error = exception.Message });
        }
    }

    public async Task<IActionResult> OnPostDeleteAsync(
        string sourceId,
        string segmentId,
        bool removeSameSource,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
            return BadRequest(new { error = "The segment removal request was invalid." });

        try
        {
            var removedCount = await _segments.DeleteAsync(
                sourceId,
                segmentId,
                removeSameSource,
                cancellationToken);
            var remaining = await _segments.QueryAsync(CreateQuery(pageSize: 1), cancellationToken);
            return new JsonResult(new
            {
                removedCount,
                remainingCount = remaining.TotalCount,
                sourceId,
                removeSameSource,
            });
        }
        catch (KeyNotFoundException exception)
        {
            return NotFound(new { error = exception.Message });
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            return BadRequest(new { error = exception.Message });
        }
    }

    private SegmentQuery CreateQuery(int pageSize) => new()
    {
            SourceId = SourceId,
            JobId = JobId,
            Search = Search,
            ReviewStatus = Review,
            AuthorizationStatus = Authorization,
            QualityAccepted = QualityAccepted,
            EnrollmentSelected = EnrollmentSelected,
            SortBy = SortBy,
            Descending = Descending,
            Offset = (PageNumber - 1) * pageSize,
            Limit = pageSize,
    };
}
