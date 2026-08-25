using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;

namespace VoiceFoundry.Web.Pages;

public sealed class IndexModel : PageModel
{
    private readonly IManagementQueryService _queryService;

    public IndexModel(IManagementQueryService queryService)
    {
        _queryService = queryService;
    }

    public ManagementOverview? Overview { get; private set; }
    public IReadOnlyList<VoiceFoundry.Core.Models.PipelineJobRecord> Jobs { get; private set; } = Array.Empty<VoiceFoundry.Core.Models.PipelineJobRecord>();

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var overviewTask = _queryService.GetOverviewAsync(cancellationToken);
        var jobsTask = _queryService.ListJobsAsync(cancellationToken);
        await Task.WhenAll(overviewTask, jobsTask);
        Overview = await overviewTask;
        Jobs = await jobsTask;
    }
}
