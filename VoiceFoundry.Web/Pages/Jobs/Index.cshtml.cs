using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Jobs;

public sealed class IndexModel : PageModel
{
    private readonly IManagementQueryService _queryService;

    public IndexModel(IManagementQueryService queryService)
    {
        _queryService = queryService;
    }

    public IReadOnlyList<PipelineJobRecord> Jobs { get; private set; } = Array.Empty<PipelineJobRecord>();

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Jobs = await _queryService.ListJobsAsync(cancellationToken);
    }
}
