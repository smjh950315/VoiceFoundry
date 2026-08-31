using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Hosting.Pipeline;

namespace VoiceFoundry.Web.Pages;

public sealed class ReadinessModel : PageModel
{
    private readonly IPipelineReadinessService _readiness;

    public ReadinessModel(IPipelineReadinessService readiness) => _readiness = readiness;

    public PipelineReadinessReport? Report { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken) =>
        Report = await _readiness.GetAsync(cancellationToken);
}
