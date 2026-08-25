using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Hosting;

namespace VoiceFoundry.Web.Pages.Sources;

[RequestSizeLimit(VoiceFoundryUploadDefaults.MaxUploadBytes)]
[RequestFormLimits(MultipartBodyLengthLimit = VoiceFoundryUploadDefaults.MaxUploadBytes)]
public sealed class UploadModel : PageModel
{
    private readonly ISourceUploadService _uploadService;
    private readonly VoiceFoundryUploadOptions _uploadOptions;

    public UploadModel(
        ISourceUploadService uploadService,
        VoiceFoundryUploadOptions uploadOptions)
    {
        _uploadService = uploadService;
        _uploadOptions = uploadOptions;
    }

    [BindProperty]
    public IFormFile? UploadFile { get; set; }

    public long MaxUploadBytes => _uploadOptions.MaxUploadBytes;

    public string AllowedExtensions => string.Join(
        ", ",
        VoiceFoundryUploadDefaults.AllowedExtensions.OrderBy(value => value));

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (UploadFile is null || UploadFile.Length == 0)
        {
            ModelState.AddModelError(nameof(UploadFile), "Select a non-empty audio or video file.");
            return Page();
        }

        try
        {
            await using var content = UploadFile.OpenReadStream();
            var source = await _uploadService.UploadAsync(
                content,
                UploadFile.FileName,
                UploadFile.Length,
                cancellationToken);

            TempData["UploadMessage"] = $"Uploaded {source.FileName} and registered source {source.Id}.";
            return RedirectToPage("/Sources/Details", new { id = source.Id });
        }
        catch (InvalidDataException exception)
        {
            ModelState.AddModelError(nameof(UploadFile), exception.Message);
            return Page();
        }
        catch (IOException)
        {
            ModelState.AddModelError(nameof(UploadFile), "The upload could not be stored. Check the configured upload directory.");
            return Page();
        }
    }
}
