using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Sources;

public sealed class DetailsModel : PageModel
{
    private readonly IManagementQueryService _queryService;

    public DetailsModel(IManagementQueryService queryService)
    {
        _queryService = queryService;
    }

    public SourceMedia? Source { get; private set; }

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken cancellationToken)
    {
        Source = await _queryService.GetSourceAsync(id, cancellationToken);
        return Source is null ? NotFound() : Page();
    }
}
