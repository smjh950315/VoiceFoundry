using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Hosting.Pipeline;

namespace VoiceFoundry.Web.Pages;

public sealed class IndexModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly IPipelineReadinessService _readinessService;

    public IndexModel(IManagementQueryService queryService, IPipelineReadinessService readinessService)
    {
        _queryService = queryService;
        _readinessService = readinessService;
    }

    public ManagementOverview? Overview { get; private set; }
    public IReadOnlyList<VoiceFoundry.Core.Models.PipelineJobRecord> Jobs { get; private set; } = Array.Empty<VoiceFoundry.Core.Models.PipelineJobRecord>();
    public PipelineReadinessReport? Readiness { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var overviewTask = _queryService.GetOverviewAsync(cancellationToken);
        var jobsTask = _queryService.ListJobsAsync(cancellationToken);
        var readinessTask = _readinessService.GetAsync(cancellationToken);
        await Task.WhenAll(overviewTask, jobsTask, readinessTask);
        Overview = await overviewTask;
        Jobs = await jobsTask;
        Readiness = await readinessTask;
    }
}
