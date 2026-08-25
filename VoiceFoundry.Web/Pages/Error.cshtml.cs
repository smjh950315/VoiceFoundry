using Microsoft.AspNetCore.Mvc.RazorPages;

namespace VoiceFoundry.Web.Pages;

public sealed class ErrorModel : PageModel
{
    public string RequestId { get; private set; } = string.Empty;

    public void OnGet()
    {
        RequestId = HttpContext.TraceIdentifier;
    }
}
