using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting.Pipeline;

namespace VoiceFoundry.Web.Pages.Jobs;

public sealed class IndexModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly IPipelineJobService _jobService;
    private readonly AvailablePipelineExecutor _executor;

    public IndexModel(
        IManagementQueryService queryService,
        IPipelineJobService jobService,
        AvailablePipelineExecutor executor)
    {
        _queryService = queryService;
        _jobService = jobService;
        _executor = executor;
    }

    public IReadOnlyList<PipelineJobRecord> Jobs { get; private set; } = Array.Empty<PipelineJobRecord>();

    public string GetRequestedStageLabel(PipelineJobRecord job)
    {
        if (job.RequestedStage is { } requestedStage)
            return requestedStage.ToString();
        var completedThrough = _executor.GetCompletedStageForContinuation(job);
        return completedThrough is null ? "Automatic profile" : $"Automatic · completed through {completedThrough}";
    }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Jobs = await _queryService.ListJobsAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostDeleteAsync(
        string jobId,
        CancellationToken cancellationToken)
    {
        try
        {
            var removed = await _jobService.DeleteAsync(jobId, cancellationToken);
            if (!removed)
                return NotFound();

            TempData["JobMessage"] = "Job history removed. Persisted stage metadata was retained.";
            return RedirectToPage();
        }
        catch (InvalidOperationException exception)
        {
            TempData["JobMessage"] = exception.Message;
            return RedirectToPage();
        }
    }
}
