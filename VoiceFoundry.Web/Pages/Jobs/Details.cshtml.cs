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
    public PipelineStage? NextStage { get; private set; }

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken cancellationToken)
    {
        Job = await _queryService.GetJobAsync(id, cancellationToken);
        if (Job is null)
            return NotFound();

        await LoadAvailableStagesAsync(Job.SourceId, cancellationToken);
        NextStage = ResolveNextStage(Job);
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

    public async Task<IActionResult> OnPostRunNextStageAsync(
        string id,
        CancellationToken cancellationToken)
    {
        try
        {
            var job = await _jobService.QueueNextStageAsync(id, cancellationToken);
            return job is null ? NotFound() : RedirectToPage(new { id = job.JobId });
        }
        catch (InvalidOperationException exception)
        {
            TempData["JobMessage"] = exception.Message;
            return RedirectToPage(new { id });
        }
    }

    public async Task<IActionResult> OnPostDeleteAsync(
        string id,
        CancellationToken cancellationToken)
    {
        try
        {
            var removed = await _jobService.DeleteAsync(id, cancellationToken);
            if (!removed)
                return NotFound();

            TempData["JobMessage"] = "Job history removed. Persisted stage metadata was retained.";
            return RedirectToPage("/Jobs/Index");
        }
        catch (InvalidOperationException exception)
        {
            TempData["JobMessage"] = exception.Message;
            return RedirectToPage(new { id });
        }
    }

    private static PipelineStage? ResolveNextStage(PipelineJobRecord job)
    {
        if (job.Status != PipelineJobStatus.Completed || job.Result is null)
            return null;

        var completedStages = job.Result.Stages
            .Where(stage => stage.Stage is PipelineStage.Extract or PipelineStage.Vad or PipelineStage.Diarize)
            .Where(stage => stage.Status == WorkerStatus.Completed)
            .ToArray();
        var currentStage = job.RequestedStage ?? (completedStages.Length == 1 ? completedStages[0].Stage : null);
        return currentStage switch
        {
            PipelineStage.Extract => PipelineStage.Vad,
            PipelineStage.Vad => PipelineStage.Diarize,
            _ => null,
        };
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
