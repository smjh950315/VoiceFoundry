using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting.Pipeline;

namespace VoiceFoundry.Web.Pages.Jobs;

public sealed class DetailsModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly IPipelineJobService _jobService;
    private readonly ISegmentManagementService _segmentService;
    private readonly AvailablePipelineExecutor _executor;

    public DetailsModel(
        IManagementQueryService queryService,
        IPipelineJobService jobService,
        ISegmentManagementService segmentService,
        AvailablePipelineExecutor executor)
    {
        _queryService = queryService;
        _jobService = jobService;
        _segmentService = segmentService;
        _executor = executor;
    }

    public PipelineJobRecord? Job { get; private set; }
    public IReadOnlySet<PipelineStage> AvailableStages { get; private set; } = new HashSet<PipelineStage>();
    public PipelineStage? NextStage { get; private set; }
    public PipelineStage? CompletedThrough { get; private set; }
    public int RelatedSegmentCount { get; private set; }

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken cancellationToken)
    {
        Job = await _queryService.GetJobAsync(id, cancellationToken);
        if (Job is null)
            return NotFound();

        await LoadAvailableStagesAsync(Job.SourceId, cancellationToken);
        RelatedSegmentCount = (await _segmentService.QueryAsync(new SegmentQuery
        {
            JobId = Job.JobId,
            ExactJobId = true,
            Limit = 1,
        }, cancellationToken)).TotalCount;
        CompletedThrough = _executor.GetCompletedStageForContinuation(Job);
        NextStage = ResolveNextStage(Job);
        return Page();
    }

    public async Task<IActionResult> OnPostCancelAsync(string id, CancellationToken cancellationToken)
    {
        var job = await _jobService.CancelAsync(id, cancellationToken);
        return job is null ? NotFound() : RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRerunStageAsync(
        string id,
        PipelineStage stage,
        CancellationToken cancellationToken)
    {
        var current = await _queryService.GetJobAsync(id, cancellationToken);
        if (current is null)
            return NotFound();

        try
        {
            var job = await _jobService.QueueStageAsync(
                current.SourceId,
                stage,
                current.JobId,
                cancellationToken);
            return RedirectToPage(new { id = job.JobId });
        }
        catch (InvalidOperationException exception)
        {
            TempData["JobMessage"] = exception.Message;
            return RedirectToPage(new { id });
        }
    }

    public async Task<IActionResult> OnPostRunNextStageAsync(
        string id,
        CancellationToken cancellationToken)
    {
        try
        {
            var job = await _jobService.QueueNextStageAsync(id, cancellationToken);
            return job is null ? NotFound() : RedirectToPage(new { id = job.JobId });
        }
        catch (InvalidOperationException exception)
        {
            TempData["JobMessage"] = exception.Message;
            return RedirectToPage(new { id });
        }
    }

    public async Task<IActionResult> OnPostDeleteAsync(
        string id,
        bool removeRelatedSegments,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _jobService.DeleteAsync(id, removeRelatedSegments, cancellationToken);
            if (!result.JobRemoved)
                return NotFound();

            TempData["JobMessage"] = removeRelatedSegments
                ? $"Job history and {result.RemovedSegmentCount} related segment(s) removed. Persisted stage metadata and artifacts were retained."
                : "Job history removed. Related segments and persisted stage metadata were retained.";
            return RedirectToPage("/Jobs/Index");
        }
        catch (InvalidOperationException exception)
        {
            TempData["JobMessage"] = exception.Message;
            return RedirectToPage(new { id });
        }
    }

    private PipelineStage? ResolveNextStage(PipelineJobRecord job)
    {
        if (job.Status != PipelineJobStatus.Completed || job.Result is null)
            return null;

        var currentStage = _executor.GetCompletedStageForContinuation(job);
        return currentStage is { } stage ? _executor.GetNextStage(stage) : null;
    }

    private async Task LoadAvailableStagesAsync(
        string sourceId,
        CancellationToken cancellationToken)
    {
        AvailableStages = await _executor.GetAvailableStagesAsync(sourceId, cancellationToken).ConfigureAwait(false);
    }
}
