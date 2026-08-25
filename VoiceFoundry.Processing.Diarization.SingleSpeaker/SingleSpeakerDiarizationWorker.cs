using System.Text.Json;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Processing.Diarization.SingleSpeaker;

/// <summary>
/// Dependency-free development backend that assigns one anonymous speaker to every speech interval.
/// It validates the diarization contract and keeps the host runnable until a real diarization runtime is selected.
/// </summary>
public sealed class SingleSpeakerDiarizationWorker : IDiarizationWorker
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public string Name => "diarization.single-speaker.development";

    public PipelineStage Stage => PipelineStage.Diarize;

    public async Task<WorkerResult<IReadOnlyList<SpeakerTurn>>> RunAsync(
        DiarizationArguments arguments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        if (!string.Equals(arguments.Backend, "single_speaker", StringComparison.OrdinalIgnoreCase))
            return WorkerResult<IReadOnlyList<SpeakerTurn>>.Blocked(
                $"The development diarization worker only supports backend 'single_speaker', not '{arguments.Backend}'.",
                "DIARIZATION_BACKEND_UNSUPPORTED");
        if (!string.Equals(arguments.Model, "development.single_speaker", StringComparison.OrdinalIgnoreCase))
            return WorkerResult<IReadOnlyList<SpeakerTurn>>.Blocked(
                $"The development diarization worker only supports model 'development.single_speaker', not '{arguments.Model}'.",
                "DIARIZATION_MODEL_UNSUPPORTED");
        if (arguments.ExpectedSpeakerCount is not null && arguments.ExpectedSpeakerCount != 1)
            return WorkerResult<IReadOnlyList<SpeakerTurn>>.Blocked(
                "The single-speaker development backend supports exactly one expected speaker.",
                "DIARIZATION_SPEAKER_COUNT_UNSUPPORTED");
        if (arguments.MinimumSpeakerCount is not null && arguments.MinimumSpeakerCount > 1 ||
            arguments.MaximumSpeakerCount is not null && arguments.MaximumSpeakerCount < 1)
            return WorkerResult<IReadOnlyList<SpeakerTurn>>.Blocked(
                "The single-speaker development backend supports one speaker.",
                "DIARIZATION_SPEAKER_RANGE_UNSUPPORTED");
        if (string.IsNullOrWhiteSpace(arguments.OutputPath))
            return WorkerResult<IReadOnlyList<SpeakerTurn>>.Failed("A diarization output path is required.", "DIARIZATION_OUTPUT_REQUIRED");
        if (!File.Exists(arguments.InputAudio.Path))
            return WorkerResult<IReadOnlyList<SpeakerTurn>>.Failed("The diarization input audio does not exist.", "DIARIZATION_INPUT_MISSING");

        var turns = new List<SpeakerTurn>(arguments.SpeechIntervals.Count);
        foreach (var interval in arguments.SpeechIntervals)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (interval.StartSeconds < 0 || interval.EndSeconds <= interval.StartSeconds)
                return WorkerResult<IReadOnlyList<SpeakerTurn>>.Failed(
                    $"Speech interval '{interval.Id}' has an invalid time range.",
                    "DIARIZATION_INTERVAL_INVALID");

            turns.Add(new SpeakerTurn
            {
                Id = $"turn-{interval.Id}",
                StartSeconds = interval.StartSeconds,
                EndSeconds = interval.EndSeconds,
                Speaker = "speaker-1",
                Confidence = interval.SpeechProbability ?? 1.0,
                Overlap = false,
            });
        }

        var outputPath = Path.GetFullPath(arguments.OutputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        await using (var stream = File.Create(outputPath))
        {
            await JsonSerializer.SerializeAsync(stream, turns, JsonOptions, cancellationToken).ConfigureAwait(false);
        }

        return WorkerResult<IReadOnlyList<SpeakerTurn>>.Completed(
            turns,
            "Development diarization assigned speaker-1 to each speech interval.");
    }
}
