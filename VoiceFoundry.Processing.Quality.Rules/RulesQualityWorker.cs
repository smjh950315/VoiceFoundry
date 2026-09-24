using System.Text.Json;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Quality.Rules;

/// <summary>
/// Applies deterministic acceptance rules to merged voice segments.
/// It does not estimate audio quality that is not already present in the segment.
/// </summary>
public sealed class RulesQualityWorker : IQualityWorker
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public string Name => "quality.rules";

    public PipelineStage Stage => PipelineStage.Quality;

    public async Task<WorkerResult<IReadOnlyList<VoiceSegment>>> RunAsync(
        QualityArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        try
        {
            ValidateArguments(arguments);
            var assessed = ApplyRules(arguments);
            var outputPath = Path.GetFullPath(arguments.OutputPath);
            var outputDirectory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(outputDirectory))
                Directory.CreateDirectory(outputDirectory);

            await using var stream = File.Create(outputPath);
            await JsonSerializer.SerializeAsync(stream, assessed, JsonOptions, cancellationToken).ConfigureAwait(false);
            var accepted = assessed.Count(segment => segment.Quality?.Accepted == true);
            return WorkerResult<IReadOnlyList<VoiceSegment>>.Completed(
                assessed,
                $"Applied quality rules to {assessed.Count} segment(s); {accepted} accepted.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<IReadOnlyList<VoiceSegment>>.Failed(
                $"{Name} failed: {exception.Message}",
                exception.GetType().Name);
        }
    }

    private static void ValidateArguments(QualityArguments arguments)
    {
        if (!File.Exists(arguments.InputAudio.Path))
            throw new FileNotFoundException("The quality input audio was not found.", arguments.InputAudio.Path);
        if (arguments.InputAudio.Duration <= TimeSpan.Zero)
            throw new ArgumentException("The quality input audio must have a positive duration.", nameof(arguments));
        if (string.IsNullOrWhiteSpace(arguments.OutputPath))
            throw new ArgumentException("A quality output path is required.", nameof(arguments));
        if (arguments.MinimumDurationSeconds < 0 || arguments.MaximumDurationSeconds < arguments.MinimumDurationSeconds)
            throw new ArgumentException("Quality duration limits are invalid.", nameof(arguments));

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var segment in arguments.Segments)
        {
            if (string.IsNullOrWhiteSpace(segment.Id) || !ids.Add(segment.Id))
                throw new ArgumentException($"Voice segment IDs must be unique and non-empty: '{segment.Id}'.", nameof(arguments));
            if (segment.StartSeconds < 0 ||
                segment.EndSeconds <= segment.StartSeconds ||
                segment.EndSeconds > arguments.InputAudio.Duration.TotalSeconds)
            {
                throw new ArgumentException(
                    $"Voice segment '{segment.Id}' has an invalid interval for the input audio.",
                    nameof(arguments));
            }
        }
    }

    private static IReadOnlyList<VoiceSegment> ApplyRules(QualityArguments arguments)
    {
        var segments = arguments.Segments.OrderBy(segment => segment.StartSeconds).ThenBy(segment => segment.Id, StringComparer.Ordinal).ToArray();
        var assessed = new List<VoiceSegment>(segments.Length);
        foreach (var segment in segments)
        {
            var flags = new HashSet<string>(segment.Quality?.Flags ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var duration = segment.EndSeconds - segment.StartSeconds;
            if (duration < arguments.MinimumDurationSeconds)
                flags.Add("duration_below_minimum");
            if (duration > arguments.MaximumDurationSeconds)
                flags.Add("duration_above_maximum");
            if (arguments.RequireTranscript && string.IsNullOrWhiteSpace(segment.Text))
                flags.Add("transcript_missing");
            if (arguments.RequireSpeakerMatch && segment.SpeakerMatch != true)
                flags.Add("speaker_not_matched");

            var overlaps = segment.Quality?.Overlap == true || segments.Any(other =>
                !string.Equals(other.Id, segment.Id, StringComparison.Ordinal) &&
                Math.Max(segment.StartSeconds, other.StartSeconds) < Math.Min(segment.EndSeconds, other.EndSeconds));
            if (arguments.RejectOverlap && overlaps)
                flags.Add("segment_overlap");

            if (arguments.MinimumSnrDb is not null)
            {
                var snrDb = segment.Quality?.SnrDb;
                if (snrDb is null)
                    flags.Add("snr_unavailable");
                else if (snrDb < arguments.MinimumSnrDb.Value)
                    flags.Add("snr_below_minimum");
            }

            AddWordTimingFlags(segment, flags);
            var quality = new QualityAssessment
            {
                Accepted = flags.Count == 0,
                Flags = flags.OrderBy(flag => flag, StringComparer.Ordinal).ToArray(),
                SnrDb = segment.Quality?.SnrDb,
                SpeechRatio = segment.Quality?.SpeechRatio,
                Clipped = segment.Quality?.Clipped,
                Overlap = overlaps,
            };
            assessed.Add(segment with { Quality = quality });
        }
        return assessed;
    }

    private static void AddWordTimingFlags(VoiceSegment segment, ISet<string> flags)
    {
        var previousEnd = segment.StartSeconds;
        foreach (var word in segment.Words.OrderBy(word => word.StartSeconds))
        {
            if (string.IsNullOrWhiteSpace(word.Word))
                flags.Add("word_empty");
            if (word.StartSeconds < segment.StartSeconds || word.EndSeconds > segment.EndSeconds || word.EndSeconds <= word.StartSeconds)
                flags.Add("word_interval_invalid");
            if (word.StartSeconds < previousEnd)
                flags.Add("word_overlap");
            previousEnd = Math.Max(previousEnd, word.EndSeconds);
        }
    }
}
