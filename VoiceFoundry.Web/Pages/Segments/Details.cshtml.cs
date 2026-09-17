using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Segments;

public sealed class DetailsModel : PageModel
{
    private readonly ISegmentManagementService _segments;
    private readonly IManagementQueryService _management;

    public DetailsModel(ISegmentManagementService segments, IManagementQueryService management)
    {
        _segments = segments;
        _management = management;
    }

    public VoiceSegment? Segment { get; private set; }
    public SegmentGateStatus? Gate { get; private set; }
    public bool OriginJobExists { get; private set; }

    [BindProperty] public ReviewStatus ReviewStatus { get; set; }
    [BindProperty, StringLength(2000)] public string? ReviewNotes { get; set; }
    [BindProperty] public AuthorizationStatus AuthorizationStatus { get; set; }
    [BindProperty, StringLength(2000)] public string? AuthorizationReason { get; set; }
    [BindProperty, StringLength(2000)] public string? EnrollmentNotes { get; set; }

    public async Task<IActionResult> OnGetAsync(string sourceId, string segmentId, CancellationToken cancellationToken)
    {
        if (!await LoadAsync(sourceId, segmentId, cancellationToken))
            return NotFound();
        PopulateInputs();
        return Page();
    }

    public Task<IActionResult> OnPostReviewAsync(string sourceId, string segmentId, CancellationToken cancellationToken) =>
        ApplyAsync(sourceId, segmentId, () => _segments.SetReviewAsync(sourceId, segmentId, ReviewStatus, Actor, ReviewNotes, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostAuthorizationAsync(string sourceId, string segmentId, CancellationToken cancellationToken) =>
        ApplyAsync(sourceId, segmentId, () => _segments.SetAuthorizationAsync(sourceId, segmentId, AuthorizationStatus, Actor, AuthorizationReason, cancellationToken), cancellationToken);

    public Task<IActionResult> OnPostEnrollmentAsync(string sourceId, string segmentId, bool selected, CancellationToken cancellationToken) =>
        ApplyAsync(sourceId, segmentId, () => _segments.SetEnrollmentAsync(sourceId, segmentId, selected, Actor, EnrollmentNotes, cancellationToken), cancellationToken);

    private string Actor => User.Identity?.Name ?? "development";

    private async Task<IActionResult> ApplyAsync(
        string sourceId,
        string segmentId,
        Func<Task<VoiceSegment>> action,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            await LoadAsync(sourceId, segmentId, cancellationToken);
            return Page();
        }

        try
        {
            await action();
            TempData["SegmentMessage"] = "Segment decision saved.";
            return RedirectToPage(new { sourceId, segmentId });
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            ModelState.AddModelError(string.Empty, exception.Message);
            await LoadAsync(sourceId, segmentId, cancellationToken);
            return Page();
        }
    }

    private async Task<bool> LoadAsync(string sourceId, string segmentId, CancellationToken cancellationToken)
    {
        Segment = await _segments.GetAsync(sourceId, segmentId, cancellationToken);
        Gate = Segment is null ? null : SegmentGateEvaluator.Evaluate(Segment);
        OriginJobExists = Segment?.PipelineRunId is { Length: > 0 } jobId &&
            await _management.GetJobAsync(jobId, cancellationToken) is not null;
        return Segment is not null;
    }

    private void PopulateInputs()
    {
        if (Segment is null)
            return;
        ReviewStatus = Segment.Review.Status;
        ReviewNotes = Segment.Review.Notes;
        AuthorizationStatus = Segment.Authorization.Status;
        AuthorizationReason = Segment.Authorization.Reason;
        EnrollmentNotes = Segment.Enrollment.Notes;
    }
}
