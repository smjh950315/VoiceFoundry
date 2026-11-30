using System.Text.Json;

namespace VoiceFoundry.Hosting.Pipeline;

internal static class M7ReportSummaryReader
{
    internal static async Task<M7DiarizationValidationStatus> ReadAsync(string? path, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new M7DiarizationValidationStatus
            {
                State = "not_configured",
                Message = "No representative M7 report is configured. Runtime readiness does not establish diarization quality.",
            };
        }
        if (!File.Exists(path))
        {
            return new M7DiarizationValidationStatus
            {
                State = "missing",
                Message = "The configured representative M7 report was not found.",
                ReportPath = path,
            };
        }

        try
        {
            await using var stream = File.OpenRead(path);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            var root = document.RootElement;
            if (!root.TryGetProperty("cases", out var cases) || cases.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("The M7 report has no cases array.");

            var rates = new List<double>();
            var limits = new List<double>();
            var stagePasses = new List<bool>();
            var speakerCountPasses = new List<bool>();
            foreach (var validationCase in cases.EnumerateArray())
            {
                if (!validationCase.TryGetProperty("stages", out var stages) ||
                    !stages.TryGetProperty("diarization", out var diarization))
                    continue;
                if (diarization.TryGetProperty("passed", out var stagePassed) &&
                    stagePassed.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    stagePasses.Add(stagePassed.GetBoolean());
                if (!diarization.TryGetProperty("metrics", out var metrics) || metrics.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var metric in metrics.EnumerateArray())
                {
                    var name = metric.TryGetProperty("name", out var metricName) ? metricName.GetString() : null;
                    if (name == "diarization_error_rate")
                    {
                        if (metric.TryGetProperty("value", out var value) && value.TryGetDouble(out var rate)) rates.Add(rate);
                        if (metric.TryGetProperty("limit", out var metricLimit) && metricLimit.TryGetDouble(out var maximum)) limits.Add(maximum);
                    }
                    else if (name == "speaker_count_matches" &&
                             metric.TryGetProperty("passed", out var countPassed) &&
                             countPassed.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        speakerCountPasses.Add(countPassed.GetBoolean());
                    }
                }
            }
            if (stagePasses.Count == 0 || rates.Count == 0)
                throw new InvalidDataException("The M7 report has no diarization metrics.");

            var passed = stagePasses.All(value => value);
            var worstRate = rates.Max();
            var limit = limits.Count == 0 ? (double?)null : limits.Min();
            return new M7DiarizationValidationStatus
            {
                State = passed ? "passed" : "failed",
                Message = passed
                    ? "The configured representative M7 diarization gate passed."
                    : "The configured representative M7 diarization gate did not pass.",
                ReportPath = path,
                ValidationSetId = root.TryGetProperty("validation_set_id", out var setId) && setId.ValueKind == JsonValueKind.String
                    ? setId.GetString()
                    : null,
                EvaluatedAt = root.TryGetProperty("evaluated_at", out var evaluatedAt) && evaluatedAt.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(evaluatedAt.GetString(), out var timestamp) ? timestamp : null,
                Passed = passed,
                DiarizationErrorRate = worstRate,
                DiarizationErrorRateLimit = limit,
                SpeakerCountMatches = speakerCountPasses.Count == 0 ? null : speakerCountPasses.All(value => value),
            };
        }
        catch (Exception exception) when (exception is JsonException or IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new M7DiarizationValidationStatus
            {
                State = "invalid",
                Message = $"The configured M7 report could not be read: {exception.Message}",
                ReportPath = path,
            };
        }
    }
}
