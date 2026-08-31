using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting;

namespace VoiceFoundry.Web.Pages.Datasets;

public sealed class IndexModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly IDatasetExportService _exportService;
    private readonly VoiceFoundryDatasetExportOptions _options;

    public IndexModel(IManagementQueryService queryService, IDatasetExportService exportService, VoiceFoundryDatasetExportOptions options)
    {
        _queryService = queryService;
        _exportService = exportService;
        _options = options;
    }

    public IReadOnlyList<ExportedDataset> Datasets { get; private set; } = Array.Empty<ExportedDataset>();
    [BindProperty, Required, StringLength(80)] public string DatasetName { get; set; } = string.Empty;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Datasets = await _queryService.ListDatasetsAsync(cancellationToken);
    }

    public async Task<IActionResult> OnPostExportAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            await OnGetAsync(cancellationToken);
            return Page();
        }
        try
        {
            var dataset = await _exportService.ExportSelectedAsync(
                DatasetName, _options.OutputRoot, User.Identity?.Name ?? "development", cancellationToken);
            TempData["DatasetMessage"] = $"Dataset '{dataset.DatasetId}' exported with {dataset.RecordCount} record(s).";
            return RedirectToPage();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            ModelState.AddModelError(string.Empty, exception.Message);
            await OnGetAsync(cancellationToken);
            return Page();
        }
    }
}
