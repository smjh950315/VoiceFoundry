using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Jobs;

public sealed class IndexModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly IPipelineJobService _jobService;

    public IndexModel(
        IManagementQueryService queryService,
        IPipelineJobService jobService)
    {
        _queryService = queryService;
        _jobService = jobService;
    }

    public IReadOnlyList<PipelineJobRecord> Jobs { get; private set; } = Array.Empty<PipelineJobRecord>();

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
