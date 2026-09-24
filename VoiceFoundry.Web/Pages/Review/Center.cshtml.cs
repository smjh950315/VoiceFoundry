using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Web.Pages.Review;

public sealed class CenterModel : PageModel
{
    private readonly ISegmentManagementService _segments;

    public CenterModel(ISegmentManagementService segments) => _segments = segments;

    public int PendingCount { get; private set; }
    public int NeedsRevisionCount { get; private set; }

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        var pending = await _segments.QueryAsync(new SegmentQuery
        {
            ReviewStatus = ReviewStatus.Pending,
            Limit = 1,
        }, cancellationToken);
        var needsRevision = await _segments.QueryAsync(new SegmentQuery
        {
            ReviewStatus = ReviewStatus.NeedsRevision,
            Limit = 1,
        }, cancellationToken);
        PendingCount = pending.TotalCount;
        NeedsRevisionCount = needsRevision.TotalCount;
    }
}
