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

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Overview = await _queryService.GetOverviewAsync(cancellationToken);
    }
}
