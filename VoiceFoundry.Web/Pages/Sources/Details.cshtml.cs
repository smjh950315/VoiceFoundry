using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Sources;

public sealed class DetailsModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly IPipelineJobService _pipelineJobService;

    public DetailsModel(
        IManagementQueryService queryService,
        IPipelineJobService pipelineJobService)
    {
        _queryService = queryService;
        _pipelineJobService = pipelineJobService;
    }

    public SourceMedia? Source { get; private set; }

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken cancellationToken)
    {
        Source = await _queryService.GetSourceAsync(id, cancellationToken);
        return Source is null ? NotFound() : Page();
    }

    public async Task<IActionResult> OnPostRunPipelineAsync(
        string id,
        CancellationToken cancellationToken)
    {
        var job = await _pipelineJobService.QueueAsync(id, cancellationToken);
        return RedirectToPage("/Jobs/Details", new { id = job.JobId });
    }
}
