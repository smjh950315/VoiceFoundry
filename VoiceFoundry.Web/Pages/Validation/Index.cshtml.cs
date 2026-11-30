using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using VoiceFoundry.Hosting;
using VoiceFoundry.Processing.Shared.Audio;
using VoiceFoundry.Validation.Reports;

namespace VoiceFoundry.Web.Pages.Validation;

public sealed class IndexModel : PageModel
{
    private const int PageSize = 50;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };
    private readonly VoiceFoundryValidationOptions _options;

    public IndexModel(VoiceFoundryValidationOptions options) => _options = options;

    [BindProperty(SupportsGet = true)] public string? CaseId { get; set; }
    [BindProperty(SupportsGet = true)] public int ErrorPage { get; set; } = 1;
    [BindProperty(SupportsGet = true)] public int TranscriptPage { get; set; } = 1;

    public M7EvaluationReport? Report { get; private set; }
    public M7CaseEvaluation? Case { get; private set; }
    public string? LoadError { get; private set; }
    public IReadOnlyList<M7DiarizationErrorSegment> ErrorSegments { get; private set; } =
        Array.Empty<M7DiarizationErrorSegment>();
    public IReadOnlyList<M7TranscriptionComparison> TranscriptionComparisons { get; private set; } =
        Array.Empty<M7TranscriptionComparison>();
    public int ErrorTotalPages { get; private set; } = 1;
    public int TranscriptTotalPages { get; private set; } = 1;

    public async Task OnGetAsync(CancellationToken cancellationToken)
    {
        Report = await LoadReportAsync(cancellationToken);
        if (Report is null)
            return;

        Case = string.IsNullOrWhiteSpace(CaseId)
            ? Report.Cases.FirstOrDefault()
            : Report.Cases.FirstOrDefault(item => string.Equals(item.CaseId, CaseId, StringComparison.OrdinalIgnoreCase));
        if (Case is null)
        {
            LoadError = $"Validation case '{CaseId}' was not found in the configured report.";
            return;
        }

        CaseId = Case.CaseId;
        if (Case.Review is null)
        {
            LoadError = "This report predates review evidence. Run M7 evaluation again to create listenable diagnostics.";
            return;
        }

        var errors = Case.Review.Diarization?.ErrorSegments
            .OrderByDescending(item => item.EndSeconds - item.StartSeconds)
            .ThenBy(item => item.StartSeconds)
            .ToArray() ?? Array.Empty<M7DiarizationErrorSegment>();
        ErrorPage = NormalizePage(ErrorPage, errors.Length, out var errorTotalPages);
        ErrorTotalPages = errorTotalPages;
        ErrorSegments = errors.Skip((ErrorPage - 1) * PageSize).Take(PageSize).ToArray();

        var comparisons = Case.Review.TranscriptionComparisons
            .OrderBy(item => item.StartSeconds)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();
        TranscriptPage = NormalizePage(TranscriptPage, comparisons.Length, out var transcriptTotalPages);
        TranscriptTotalPages = transcriptTotalPages;
        TranscriptionComparisons = comparisons.Skip((TranscriptPage - 1) * PageSize).Take(PageSize).ToArray();
    }

    public async Task<IActionResult> OnGetPreviewAsync(
        string caseId,
        string itemId,
        string kind,
        CancellationToken cancellationToken)
    {
        var report = await LoadReportAsync(cancellationToken);
        var validationCase = report?.Cases.FirstOrDefault(
            item => string.Equals(item.CaseId, caseId, StringComparison.OrdinalIgnoreCase));
        if (validationCase?.Review is null)
            return NotFound();

        double startSeconds;
        double endSeconds;
        if (string.Equals(kind, "diarization", StringComparison.OrdinalIgnoreCase))
        {
            var item = validationCase.Review.Diarization?.ErrorSegments.FirstOrDefault(
                value => string.Equals(value.Id, itemId, StringComparison.Ordinal));
            if (item is null)
                return NotFound();
            startSeconds = item.StartSeconds;
            endSeconds = item.EndSeconds;
        }
        else if (string.Equals(kind, "transcription", StringComparison.OrdinalIgnoreCase))
        {
            var item = validationCase.Review.TranscriptionComparisons.FirstOrDefault(
                value => string.Equals(value.Id, itemId, StringComparison.Ordinal));
            if (item is null)
                return NotFound();
            startSeconds = item.StartSeconds;
            endSeconds = item.EndSeconds;
        }
        else
        {
            return BadRequest();
        }

        try
        {
            var preview = await WaveSegmentClipper.CreateAsync(
                validationCase.Review.AudioPath,
                startSeconds,
                endSeconds,
                60,
                cancellationToken);
            return File(preview, "audio/wav");
        }
        catch (FileNotFoundException)
        {
            return NotFound();
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new ObjectResult(exception.Message) { StatusCode = StatusCodes.Status422UnprocessableEntity };
        }
    }

    private async Task<M7EvaluationReport?> LoadReportAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.LatestM7ReportPath))
        {
            LoadError = "No latest M7 report is configured. Set VoiceFoundry:Validation:LatestM7ReportPath.";
            return null;
        }
        if (!System.IO.File.Exists(_options.LatestM7ReportPath))
        {
            LoadError = "The configured latest M7 report was not found.";
            return null;
        }

        try
        {
            await using var stream = System.IO.File.OpenRead(_options.LatestM7ReportPath);
            return await JsonSerializer.DeserializeAsync<M7EvaluationReport>(stream, JsonOptions, cancellationToken);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            LoadError = $"The configured M7 report could not be read: {exception.Message}";
            return null;
        }
    }

    private static int NormalizePage(int requestedPage, int itemCount, out int totalPages)
    {
        totalPages = Math.Max(1, (int)Math.Ceiling(itemCount / (double)PageSize));
        return Math.Clamp(requestedPage, 1, totalPages);
    }
}
