using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting.Pipeline;

namespace VoiceFoundry.Web.Pages.Sources;

public sealed class DetailsModel : PageModel
{
    private readonly IManagementQueryService _queryService;
    private readonly IPipelineJobService _pipelineJobService;
    private readonly PipelineJobDiarizationConfigurationFactory _configurationFactory;
    private readonly DiarizationExecutionProfileCatalog _executionProfiles;
    private readonly IDiarizationExecutionProfileReadinessService _executionProfileReadiness;

    public DetailsModel(
        IManagementQueryService queryService,
        IPipelineJobService pipelineJobService,
        PipelineJobDiarizationConfigurationFactory configurationFactory,
        DiarizationExecutionProfileCatalog executionProfiles,
        IDiarizationExecutionProfileReadinessService executionProfileReadiness)
    {
        _queryService = queryService;
        _pipelineJobService = pipelineJobService;
        _configurationFactory = configurationFactory;
        _executionProfiles = executionProfiles;
        _executionProfileReadiness = executionProfileReadiness;
    }

    public SourceMedia? Source { get; private set; }
    public PipelineJobDiarizationConfiguration? DiarizationConfiguration { get; private set; }
    public IReadOnlyList<DiarizationExecutionProfileReadiness> ExecutionProfiles { get; private set; } =
        Array.Empty<DiarizationExecutionProfileReadiness>();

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
}
