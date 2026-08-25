using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Sources;

public sealed class IndexModel : PageModel
{
    private readonly IManagementQueryService _queryService;

    public IndexModel(IManagementQueryService queryService)
    {
        _queryService = queryService;
    }

    public IReadOnlyList<SourceMedia> Sources { get; private set; } = Array.Empty<SourceMedia>();

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Sources = await _queryService.ListSourcesAsync(cancellationToken);
    }
}
