using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Workers.Diarization;
using VoiceFoundry.Workers.FFmpeg;
using VoiceFoundry.Workers.Vad;

namespace VoiceFoundry.Hosting.Pipeline;

/// <summary>Runs the explicitly available management pipeline profile.</summary>
public sealed class AvailablePipelineExecutor
{
    public const string Profile = "development-m1-m3";

    private readonly IAudioExtractionCatalog _audioExtractionCatalog;
    private readonly ISpeechIntervalCatalog _speechIntervalCatalog;
    private readonly ISpeakerTurnCatalog _speakerTurnCatalog;
    private readonly VoiceFoundryPipelineOptions _options;

    public AvailablePipelineExecutor(
        IAudioExtractionCatalog audioExtractionCatalog,
        ISpeechIntervalCatalog speechIntervalCatalog,
        ISpeakerTurnCatalog speakerTurnCatalog,
        VoiceFoundryPipelineOptions options)
    {
        _audioExtractionCatalog = audioExtractionCatalog;
        _speechIntervalCatalog = speechIntervalCatalog;
        _speakerTurnCatalog = speakerTurnCatalog;
        _options = options;
    }

    public async Task<PipelineRunResult> ExecuteAsync(
        SourceMedia source,
        string runId,
        Func<PipelineStage, Task> reportStageAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentNullException.ThrowIfNull(reportStageAsync);

        var runRoot = Path.Combine(_options.OutputRoot, runId);
        var audioRoot = Path.Combine(runRoot, "audio");
        var outputRoot = Path.Combine(runRoot, "stages");
        Directory.CreateDirectory(audioRoot);
        Directory.CreateDirectory(outputRoot);

        var stages = new List<PipelineStageResult>();

        await reportStageAsync(PipelineStage.Extract).ConfigureAwait(false);
        var extractionStarted = DateTimeOffset.UtcNow;
        var extraction = await new FFmpegAudioExtractor().RunAsync(
            new ExtractAudioArguments
            {
                RunId = runId,
                Source = source,
                OutputDirectory = audioRoot,
                SampleRate = 44_100,
                Channels = 1,
            },
            cancellationToken).ConfigureAwait(false);
        var extractionFinished = DateTimeOffset.UtcNow;
        stages.Add(CreateStageResult(PipelineStage.Extract, extraction, extractionStarted, extractionFinished));
        EnsureCompleted(extraction, PipelineStage.Extract);
        var artifact = extraction.Output!;
        await _audioExtractionCatalog.UpsertAsync(
            new AudioExtractionRecord
            {
                RunId = runId,
                SourceId = source.Id,
                Artifact = artifact,
                CompletedAt = extractionFinished,
            },
            cancellationToken).ConfigureAwait(false);

        await reportStageAsync(PipelineStage.Vad).ConfigureAwait(false);
        var vadStarted = DateTimeOffset.UtcNow;
        var vad = await new EnergyVadWorker().RunAsync(
            new VadArguments
            {
                RunId = runId,
                Source = source,
                InputAudio = artifact,
                OutputPath = Path.Combine(outputRoot, "vad.json"),
                Backend = "energy",
                SampleRate = 44_100,
                Threshold = 0.02,
            },
            cancellationToken).ConfigureAwait(false);
        var vadFinished = DateTimeOffset.UtcNow;
        stages.Add(CreateStageResult(PipelineStage.Vad, vad, vadStarted, vadFinished));
        EnsureCompleted(vad, PipelineStage.Vad);
        var intervals = vad.Output!;
        await _speechIntervalCatalog.UpsertAsync(
            new SpeechDetectionRecord
            {
                RunId = runId,
                SourceId = source.Id,
                OutputPath = Path.Combine(outputRoot, "vad.json"),
                Intervals = intervals,
                CompletedAt = vadFinished,
            },
            cancellationToken).ConfigureAwait(false);

        await reportStageAsync(PipelineStage.Diarize).ConfigureAwait(false);
        var diarizationStarted = DateTimeOffset.UtcNow;
        var diarization = await new SingleSpeakerDiarizationWorker().RunAsync(
            new DiarizationArguments
            {
                RunId = runId,
                Source = source,
                InputAudio = artifact,
                SpeechIntervals = intervals,
                OutputPath = Path.Combine(outputRoot, "diarization.json"),
                Backend = "single_speaker",
                Model = "development.single_speaker",
                ExpectedSpeakerCount = 1,
                MinimumSpeakerCount = 1,
                MaximumSpeakerCount = 1,
            },
            cancellationToken).ConfigureAwait(false);
        var diarizationFinished = DateTimeOffset.UtcNow;
        stages.Add(CreateStageResult(PipelineStage.Diarize, diarization, diarizationStarted, diarizationFinished));
        EnsureCompleted(diarization, PipelineStage.Diarize);
        var turns = diarization.Output!;
        await _speakerTurnCatalog.UpsertAsync(
            new SpeakerDiarizationRecord
            {
                RunId = runId,
                SourceId = source.Id,
                Backend = "single_speaker",
                Model = "development.single_speaker",
                InputAudioPath = artifact.Path,
                OutputPath = Path.Combine(outputRoot, "diarization.json"),
                Turns = turns,
                CompletedAt = diarizationFinished,
            },
            cancellationToken).ConfigureAwait(false);

        foreach (var skippedStage in new[]
                 {
                     PipelineStage.Separate,
                     PipelineStage.SpeakerIdentification,
                     PipelineStage.Transcribe,
                     PipelineStage.Quality,
                     PipelineStage.Review,
                     PipelineStage.Export,
                 })
        {
            var now = DateTimeOffset.UtcNow;
            stages.Add(new PipelineStageResult
            {
                Stage = skippedStage,
                Status = WorkerStatus.Skipped,
                Message = "Not enabled by the development management profile; model/configuration contracts are required.",
                StartedAt = now,
                FinishedAt = now,
            });
        }

        return new PipelineRunResult
        {
            RunId = runId,
            Source = source,
            Status = WorkerStatus.Completed,
            Stages = stages,
            Segments = Array.Empty<VoiceSegment>(),
        };
    }

    private static PipelineStageResult CreateStageResult<T>(
        PipelineStage stage,
        WorkerResult<T> result,
        DateTimeOffset startedAt,
        DateTimeOffset finishedAt) => new()
    {
        Stage = stage,
        Status = result.Status,
        Message = result.Message,
        StartedAt = startedAt,
        FinishedAt = finishedAt,
        Diagnostics = result.Diagnostics,
    };

    private static void EnsureCompleted<T>(WorkerResult<T> result, PipelineStage stage)
    {
        if (result.Status == WorkerStatus.Completed && result.Output is not null)
            return;

        throw new InvalidOperationException(
            $"Pipeline stage '{stage}' did not complete: {result.Message ?? result.Status.ToString()}.");
    }
}
