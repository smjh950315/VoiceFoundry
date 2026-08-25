using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Datasets;

public sealed class IndexModel : PageModel
{
    private readonly IManagementQueryService _queryService;

    public IndexModel(IManagementQueryService queryService)
    {
        _queryService = queryService;
    }

    public IReadOnlyList<ExportedDataset> Datasets { get; private set; } = Array.Empty<ExportedDataset>();

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Datasets = await _queryService.ListDatasetsAsync(cancellationToken);
    }
}
