using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting;
using VoiceFoundry.Hosting.Pipeline;

namespace VoiceFoundry.Web.Pages.Sources;

public sealed class DetailsModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly ISourceManagementService _sourceManagementService;
    private readonly IPipelineJobService _pipelineJobService;
    private readonly PipelineJobDiarizationConfigurationFactory _configurationFactory;
    private readonly DiarizationExecutionProfileCatalog _executionProfiles;
    private readonly IDiarizationExecutionProfileReadinessService _executionProfileReadiness;
    private readonly VoiceFoundryPipelineOptions _pipelineOptions;

    public DetailsModel(
        IManagementQueryService queryService,
        ISourceManagementService sourceManagementService,
        IPipelineJobService pipelineJobService,
        PipelineJobDiarizationConfigurationFactory configurationFactory,
        DiarizationExecutionProfileCatalog executionProfiles,
        IDiarizationExecutionProfileReadinessService executionProfileReadiness,
        VoiceFoundryPipelineOptions pipelineOptions)
    {
        _queryService = queryService;
        _sourceManagementService = sourceManagementService;
        _pipelineJobService = pipelineJobService;
        _configurationFactory = configurationFactory;
        _executionProfiles = executionProfiles;
        _executionProfileReadiness = executionProfileReadiness;
        _pipelineOptions = pipelineOptions;
    }

    public SourceMedia? Source { get; private set; }
    public PipelineJobDiarizationConfiguration? DiarizationConfiguration { get; private set; }
    public IReadOnlyList<DiarizationExecutionProfileReadiness> ExecutionProfiles { get; private set; } =
        Array.Empty<DiarizationExecutionProfileReadiness>();
    public IReadOnlyList<PipelineStageSummary> AutomaticStages => BuildAutomaticStages();

    [BindProperty, Required]
    public string ExecutionProfileId { get; set; } = string.Empty;

    [BindProperty, Range(0.000001, 1.999999)]
    public double EmbeddingDistanceThreshold { get; set; }

    [BindProperty, Range(1, int.MaxValue)]
    public int? ExpectedSpeakerCount { get; set; }

    [BindProperty, Range(1, int.MaxValue)]
    public int? MinimumSpeakerCount { get; set; }

    [BindProperty, Range(1, int.MaxValue)]
    public int? MaximumSpeakerCount { get; set; }

    public async Task<IActionResult> OnGetAsync(string id, CancellationToken cancellationToken)
    {
        if (!await LoadAsync(id, cancellationToken).ConfigureAwait(false))
            return NotFound();
        ApplyDefaults(DiarizationConfiguration!);
        return Page();
    }

    public async Task<IActionResult> OnPostRunPipelineAsync(
        string id,
        CancellationToken cancellationToken)
    {
        if (!await LoadAsync(id, cancellationToken).ConfigureAwait(false))
            return NotFound();

        try
        {
            PipelineJobRecord job;
            if (string.Equals(DiarizationConfiguration!.Backend, "community1_onnx", StringComparison.OrdinalIgnoreCase))
            {
                if (!ModelState.IsValid)
                    return Page();
                job = await _pipelineJobService.QueueAsync(id, new PipelineJobDiarizationOptions
                {
                    ExecutionProfileId = ExecutionProfileId,
                    EmbeddingDistanceThreshold = EmbeddingDistanceThreshold,
                    ExpectedSpeakerCount = ExpectedSpeakerCount,
                    MinimumSpeakerCount = MinimumSpeakerCount,
                    MaximumSpeakerCount = MaximumSpeakerCount,
                }, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                job = await _pipelineJobService.QueueAsync(id, cancellationToken).ConfigureAwait(false);
            }
            return RedirectToPage("/Jobs/Details", new { id = job.JobId });
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            ModelState.AddModelError(string.Empty, exception.Message);
            return Page();
        }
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
            return RedirectToPage("/Sources/Index");
        }
        catch (InvalidOperationException exception)
        {
            TempData["SourceError"] = exception.Message;
            return RedirectToPage(new { id });
        }
    }

    private async Task<bool> LoadAsync(string id, CancellationToken cancellationToken)
    {
        Source = await _queryService.GetSourceAsync(id, cancellationToken).ConfigureAwait(false);
        DiarizationConfiguration = _configurationFactory.Create();
        if (string.Equals(DiarizationConfiguration.Backend, "community1_onnx", StringComparison.OrdinalIgnoreCase))
        {
            ExecutionProfiles = await _executionProfileReadiness.CheckAllAsync(cancellationToken).ConfigureAwait(false);
        }
        return Source is not null;
    }

    private void ApplyDefaults(PipelineJobDiarizationConfiguration configuration)
    {
        EmbeddingDistanceThreshold = configuration.EmbeddingDistanceThreshold;
        ExecutionProfileId = configuration.ExecutionProfileId ?? _executionProfiles.DefaultProfile.Id;
        ExpectedSpeakerCount = configuration.ExpectedSpeakerCount;
        MinimumSpeakerCount = configuration.MinimumSpeakerCount;
        MaximumSpeakerCount = configuration.MaximumSpeakerCount;
    }

    private IReadOnlyList<PipelineStageSummary> BuildAutomaticStages()
    {
        var stages = new List<PipelineStageSummary>
        {
            new(PipelineStage.Extract, "Prepare audio"),
        };
        if (_pipelineOptions.MaximumAutomaticStage == PipelineStage.Extract)
            return stages;

        if (_pipelineOptions.EnableSeparation)
        {
            stages.Add(new(PipelineStage.Separate, "Separate vocals"));
            if (_pipelineOptions.MaximumAutomaticStage == PipelineStage.Separate)
                return stages;
        }

        foreach (var stage in new[]
        {
            new PipelineStageSummary(PipelineStage.Vad, "Find speech"),
            new PipelineStageSummary(PipelineStage.Diarize, "Identify speakers"),
            new PipelineStageSummary(PipelineStage.SpeakerIdentification, "Match target voice"),
            new PipelineStageSummary(PipelineStage.Transcribe, "Create transcript"),
            new PipelineStageSummary(PipelineStage.Align, "Align words"),
            new PipelineStageSummary(PipelineStage.Quality, "Check quality"),
        })
        {
            if (!_pipelineOptions.IsStageConfigured(stage.Stage))
                break;
            stages.Add(stage);
            if (_pipelineOptions.MaximumAutomaticStage == stage.Stage)
                break;
        }

        return stages;
    }

    public sealed record PipelineStageSummary(PipelineStage Stage, string Label);
}
