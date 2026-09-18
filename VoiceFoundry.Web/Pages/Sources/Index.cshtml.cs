using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Sources;

public sealed class IndexModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly ISourceManagementService _sourceManagementService;

    public IndexModel(
        IManagementQueryService queryService,
        ISourceManagementService sourceManagementService)
    {
        _queryService = queryService;
        _sourceManagementService = sourceManagementService;
    }

    public IReadOnlyList<SourceMedia> Sources { get; private set; } = Array.Empty<SourceMedia>();

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Sources = await _queryService.ListSourcesAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostDeleteAsync(
        string id,
        bool removeRelatedData,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await _sourceManagementService.DeleteAsync(
                id,
                removeRelatedData,
                cancellationToken).ConfigureAwait(false);
            if (!result.SourceRemoved)
                return NotFound();

            TempData["SourceMessage"] = removeRelatedData
                ? $"Source, {result.RemovedSegmentCount} related segment(s), and {result.RemovedMetadataCount} processing metadata record(s) removed. Media, artifacts, and exported datasets were retained."
                : "Source removed from the catalog. Related segments, processing metadata, media, artifacts, and exported datasets were retained.";
        }
        catch (InvalidOperationException exception)
        {
            TempData["SourceError"] = exception.Message;
        }

        return RedirectToPage();
    }
}
