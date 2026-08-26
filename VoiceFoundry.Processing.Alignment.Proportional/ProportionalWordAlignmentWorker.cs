using System.Text;
using System.Text.Json;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Alignment.Proportional;

/// <summary>
/// Projects transcript text units across an existing coarse interval.
/// This is a deterministic fallback and does not inspect the waveform.
/// </summary>
public sealed class ProportionalWordAlignmentWorker : IWordAlignmentWorker
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public string Name => "alignment.proportional";

    public PipelineStage Stage => PipelineStage.Align;

    public async Task<WorkerResult<IReadOnlyList<TranscriptSegment>>> RunAsync(
        WordAlignmentArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        try
        {
            ValidateArguments(arguments);
            var aligned = new List<TranscriptSegment>(arguments.Transcripts.Count);
            foreach (var transcript in arguments.Transcripts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                aligned.Add(transcript with { Words = CreateTimings(transcript) });
            }

            var outputPath = Path.GetFullPath(arguments.OutputPath);
            var outputDirectory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrWhiteSpace(outputDirectory))
                Directory.CreateDirectory(outputDirectory);
            await using var stream = File.Create(outputPath);
            await JsonSerializer.SerializeAsync(stream, aligned, JsonOptions, cancellationToken).ConfigureAwait(false);
            return WorkerResult<IReadOnlyList<TranscriptSegment>>.Completed(
                aligned,
                $"Projected timing for {aligned.Sum(item => item.Words.Count)} text unit(s); waveform-based alignment remains a separate backend.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return WorkerResult<IReadOnlyList<TranscriptSegment>>.Failed(
                $"{Name} failed: {exception.Message}",
                exception.GetType().Name);
        }
    }

    private static void ValidateArguments(WordAlignmentArguments arguments)
    {
        if (!string.Equals(arguments.Backend, "proportional", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException($"The proportional aligner requires backend 'proportional', not '{arguments.Backend}'.");
        if (!File.Exists(arguments.InputAudio.Path))
            throw new FileNotFoundException("The alignment input audio was not found.", arguments.InputAudio.Path);
        if (arguments.InputAudio.Duration <= TimeSpan.Zero)
            throw new ArgumentException("The alignment input audio must have a positive duration.", nameof(arguments));
        if (string.IsNullOrWhiteSpace(arguments.OutputPath))
            throw new ArgumentException("An alignment output path is required.", nameof(arguments));
        foreach (var transcript in arguments.Transcripts)
        {
            if (string.IsNullOrWhiteSpace(transcript.Id) ||
                transcript.StartSeconds < 0 ||
                transcript.EndSeconds <= transcript.StartSeconds ||
                transcript.EndSeconds > arguments.InputAudio.Duration.TotalSeconds)
            {
                throw new ArgumentException(
                    $"Transcript '{transcript.Id}' has an invalid interval for the input audio.",
                    nameof(arguments));
            }
            if (arguments.RequireNonEmptyTranscript && string.IsNullOrWhiteSpace(transcript.Text))
                throw new ArgumentException($"Transcript '{transcript.Id}' has no text to align.", nameof(arguments));
        }
    }

    private static IReadOnlyList<WordTiming> CreateTimings(TranscriptSegment transcript)
    {
        var units = Tokenize(transcript.Text);
        if (units.Count == 0)
            return Array.Empty<WordTiming>();

        var totalWeight = units.Sum(unit => Math.Max(1, unit.Length));
        var duration = transcript.EndSeconds - transcript.StartSeconds;
        var cursor = transcript.StartSeconds;
        var timings = new List<WordTiming>(units.Count);
        for (var index = 0; index < units.Count; index++)
        {
            var end = index == units.Count - 1
                ? transcript.EndSeconds
                : cursor + duration * Math.Max(1, units[index].Length) / totalWeight;
            timings.Add(new WordTiming
            {
                Word = units[index],
                StartSeconds = cursor,
                EndSeconds = end,
            });
            cursor = end;
        }
        return timings;
    }

    private static IReadOnlyList<string> Tokenize(string text)
    {
        var units = new List<string>();
        var current = new StringBuilder();
        foreach (var character in text)
        {
            if (IsCjk(character))
            {
                AddCurrent(units, current);
                units.Add(character.ToString());
            }
            else if (char.IsLetterOrDigit(character))
            {
                current.Append(character);
            }
            else
            {
                AddCurrent(units, current);
            }
        }
        AddCurrent(units, current);
        return units;
    }

    private static void AddCurrent(ICollection<string> units, StringBuilder current)
    {
        if (current.Length == 0)
            return;
        units.Add(current.ToString());
        current.Clear();
    }

    private static bool IsCjk(char character) =>
        character is >= '\u3040' and <= '\u30ff' or
        >= '\u3400' and <= '\u4dbf' or
        >= '\u4e00' and <= '\u9fff' or
        >= '\uf900' and <= '\ufaff';
}
