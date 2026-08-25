using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Jobs;

public sealed class DetailsModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly IPipelineJobService _jobService;

    public DetailsModel(IManagementQueryService queryService, IPipelineJobService jobService)
    {
        _queryService = queryService;
        _jobService = jobService;
    }

    public PipelineJobRecord? Job { get; private set; }

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken cancellationToken)
    {
        Job = await _queryService.GetJobAsync(id, cancellationToken);
        return Job is null ? NotFound() : Page();
    }

    public async Task<IActionResult> OnPostCancelAsync(string id, CancellationToken cancellationToken)
    {
        var job = await _jobService.CancelAsync(id, cancellationToken);
        return job is null ? NotFound() : RedirectToPage(new { id });
    }
}
