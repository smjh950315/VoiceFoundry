using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Jobs;

public sealed class DetailsModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly IPipelineJobService _jobService;
    private readonly IAudioExtractionCatalog _audioExtractionCatalog;
    private readonly ISpeechIntervalCatalog _speechIntervalCatalog;

    public DetailsModel(
        IManagementQueryService queryService,
        IPipelineJobService jobService,
        IAudioExtractionCatalog audioExtractionCatalog,
        ISpeechIntervalCatalog speechIntervalCatalog)
    {
        _queryService = queryService;
        _jobService = jobService;
        _audioExtractionCatalog = audioExtractionCatalog;
        _speechIntervalCatalog = speechIntervalCatalog;
    }

    public PipelineJobRecord? Job { get; private set; }
    public IReadOnlySet<PipelineStage> AvailableStages { get; private set; } = new HashSet<PipelineStage>();

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken cancellationToken)
    {
        Job = await _queryService.GetJobAsync(id, cancellationToken);
        if (Job is null)
            return NotFound();

        await LoadAvailableStagesAsync(Job.SourceId, cancellationToken);
        return Page();
    }

    public async Task<IActionResult> OnPostCancelAsync(string id, CancellationToken cancellationToken)
    {
        var job = await _jobService.CancelAsync(id, cancellationToken);
        return job is null ? NotFound() : RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRerunStageAsync(
        string id,
        PipelineStage stage,
        CancellationToken cancellationToken)
    {
        var current = await _queryService.GetJobAsync(id, cancellationToken);
        if (current is null)
            return NotFound();

        try
        {
            var job = await _jobService.QueueStageAsync(
                current.SourceId,
                stage,
                current.JobId,
                cancellationToken);
            return RedirectToPage(new { id = job.JobId });
        }
        catch (InvalidOperationException exception)
        {
            TempData["JobMessage"] = exception.Message;
            return RedirectToPage(new { id });
        }
    }

    private async Task LoadAvailableStagesAsync(
        string sourceId,
        CancellationToken cancellationToken)
    {
        var extractionTask = _audioExtractionCatalog.GetLatestBySourceAsync(sourceId, cancellationToken);
        var vadTask = _speechIntervalCatalog.GetLatestBySourceAsync(sourceId, cancellationToken);
        await Task.WhenAll(extractionTask, vadTask).ConfigureAwait(false);

        var available = new HashSet<PipelineStage> { PipelineStage.Extract };
        var extraction = await extractionTask.ConfigureAwait(false);
        var vad = await vadTask.ConfigureAwait(false);
        if (extraction is not null)
            available.Add(PipelineStage.Vad);
        if (extraction is not null &&
            vad is not null &&
            (string.IsNullOrWhiteSpace(vad.InputRunId) || string.Equals(vad.InputRunId, extraction.RunId, StringComparison.Ordinal)))
        {
            available.Add(PipelineStage.Diarize);
        }

        AvailableStages = available;
    }
}
