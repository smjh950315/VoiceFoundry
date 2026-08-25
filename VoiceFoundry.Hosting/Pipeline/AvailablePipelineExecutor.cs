using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Pipeline;

/// <summary>Runs the explicitly available management pipeline profile and stage reruns.</summary>
public sealed class AvailablePipelineExecutor
{
    public const string Profile = "development-m1-m3";

    private readonly IAudioExtractionCatalog _audioExtractionCatalog;
    private readonly ISpeechIntervalCatalog _speechIntervalCatalog;
    private readonly ISpeakerTurnCatalog _speakerTurnCatalog;
    private readonly IServiceScopeFactory _scopeFactory;

    private readonly VoiceFoundryPipelineOptions _options;

    public AvailablePipelineExecutor(
        IAudioExtractionCatalog audioExtractionCatalog,
        ISpeechIntervalCatalog speechIntervalCatalog,
        ISpeakerTurnCatalog speakerTurnCatalog,
        IServiceScopeFactory scopeFactory,
        VoiceFoundryPipelineOptions options)
    {
        _audioExtractionCatalog = audioExtractionCatalog;
        _speechIntervalCatalog = speechIntervalCatalog;
        _speakerTurnCatalog = speakerTurnCatalog;
        _scopeFactory = scopeFactory;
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

        await using var scope = _scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var stages = new List<PipelineStageResult>();
        var extraction = await RunExtractionAsync(source, runId, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
        stages.Add(extraction.Stage);

        var vad = await RunVadAsync(source, runId, extraction.Record.RunId, extraction.Artifact, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
        stages.Add(vad.Stage);

        var diarization = await RunDiarizationAsync(
            source,
            runId,
            vad.Record.RunId,
            extraction.Artifact,
            vad.Intervals,
            services,
            reportStageAsync,
            cancellationToken).ConfigureAwait(false);
        stages.Add(diarization.Stage);

        AddSkippedStages(stages);
        return CreateRunResult(runId, source, stages);
    }

    public async Task<PipelineRunResult> ExecuteStageAsync(
        SourceMedia source,
        string runId,
        PipelineStage requestedStage,
        string? inputRunId,
        Func<PipelineStage, Task> reportStageAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentNullException.ThrowIfNull(reportStageAsync);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var stages = new List<PipelineStageResult>();
        switch (requestedStage)
        {
            case PipelineStage.Extract:
            {
                var extraction = await RunExtractionAsync(source, runId, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
                stages.Add(extraction.Stage);
                break;
            }
            case PipelineStage.Vad:
            {
                var extraction = await RequireExtractionAsync(source.Id, inputRunId, cancellationToken).ConfigureAwait(false);
                var vad = await RunVadAsync(source, runId, extraction.RunId, extraction.Artifact, services, reportStageAsync, cancellationToken).ConfigureAwait(false);
                stages.Add(vad.Stage);
                break;
            }
            case PipelineStage.Diarize:
            {
                var vad = await RequireVadAsync(source.Id, inputRunId, cancellationToken).ConfigureAwait(false);
                var extraction = await RequireExtractionAsync(source.Id, vad.InputRunId, cancellationToken).ConfigureAwait(false);
                var diarization = await RunDiarizationAsync(
                    source,
                    runId,
                    vad.RunId,
                    extraction.Artifact,
                    vad.Intervals,
                    services,
                    reportStageAsync,
                    cancellationToken).ConfigureAwait(false);
                stages.Add(diarization.Stage);
                break;
            }
            default:
                throw new InvalidOperationException(
                    $"Stage '{requestedStage}' is not available in the '{Profile}' management profile.");
        }

        return CreateRunResult(runId, source, stages);
    }

    private async Task<(AudioExtractionRecord Record, AudioArtifact Artifact, PipelineStageResult Stage)> RunExtractionAsync(
        SourceMedia source,
        string runId,
        IServiceProvider services,
        Func<PipelineStage, Task> reportStageAsync,
        CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.Extract).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var result = await services.GetRequiredService<IAudioExtractor>().RunAsync(
            new ExtractAudioArguments
            {
                RunId = runId,
                Source = source,
                OutputDirectory = Path.Combine(_options.OutputRoot, runId, "audio"),
                SampleRate = 44_100,
                Channels = 1,
            },
            cancellationToken).ConfigureAwait(false);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.Extract, result, started, finished);
        EnsureCompleted(result, PipelineStage.Extract);

        var record = new AudioExtractionRecord
        {
            RunId = runId,
            SourceId = source.Id,
            Artifact = result.Output!,
            CompletedAt = finished,
        };
        await _audioExtractionCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        return (record, result.Output!, stage);
    }

    private async Task<(SpeechDetectionRecord Record, IReadOnlyList<SpeechInterval> Intervals, PipelineStageResult Stage)> RunVadAsync(
        SourceMedia source,
        string runId,
        string extractionRunId,
        AudioArtifact artifact,
        IServiceProvider services,
        Func<PipelineStage, Task> reportStageAsync,
        CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.Vad).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var outputPath = Path.Combine(_options.OutputRoot, runId, "stages", "vad.json");
        var result = await services.GetRequiredService<IVadWorker>().RunAsync(
            new VadArguments
            {
                RunId = runId,
                Source = source,
                InputAudio = artifact,
                OutputPath = outputPath,
                Backend = _options.VadBackend,
                SampleRate = _options.VadSampleRate,
                Threshold = _options.VadThreshold,
            },
            cancellationToken).ConfigureAwait(false);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.Vad, result, started, finished);
        EnsureCompleted(result, PipelineStage.Vad);

        var record = new SpeechDetectionRecord
        {
            RunId = runId,
            SourceId = source.Id,
            InputRunId = extractionRunId,
            OutputPath = outputPath,
            Intervals = result.Output!,
            CompletedAt = finished,
        };
        await _speechIntervalCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        return (record, result.Output!, stage);
    }

    private async Task<(SpeakerDiarizationRecord Record, PipelineStageResult Stage)> RunDiarizationAsync(
        SourceMedia source,
        string runId,
        string vadRunId,
        AudioArtifact artifact,
        IReadOnlyList<SpeechInterval> intervals,
        IServiceProvider services,
        Func<PipelineStage, Task> reportStageAsync,
        CancellationToken cancellationToken)
    {
        await reportStageAsync(PipelineStage.Diarize).ConfigureAwait(false);
        var started = DateTimeOffset.UtcNow;
        var outputPath = Path.Combine(_options.OutputRoot, runId, "stages", "diarization.json");
        var result = await services.GetRequiredService<IDiarizationWorker>().RunAsync(
            new DiarizationArguments
            {
                RunId = runId,
                Source = source,
                InputAudio = artifact,
                SpeechIntervals = intervals,
                OutputPath = outputPath,
                Backend = "single_speaker",
                Model = "development.single_speaker",
                ExpectedSpeakerCount = 1,
                MinimumSpeakerCount = 1,
                MaximumSpeakerCount = 1,
            },
            cancellationToken).ConfigureAwait(false);
        var finished = DateTimeOffset.UtcNow;
        var stage = CreateStageResult(PipelineStage.Diarize, result, started, finished);
        EnsureCompleted(result, PipelineStage.Diarize);

        var record = new SpeakerDiarizationRecord
        {
            RunId = runId,
            SourceId = source.Id,
            InputRunId = vadRunId,
            Backend = "single_speaker",
            Model = "development.single_speaker",
            InputAudioPath = artifact.Path,
            OutputPath = outputPath,
            Turns = result.Output!,
            CompletedAt = finished,
        };
        await _speakerTurnCatalog.UpsertAsync(record, cancellationToken).ConfigureAwait(false);
        return (record, stage);
    }

    private async Task<AudioExtractionRecord> RequireExtractionAsync(
        string sourceId,
        string? runId,
        CancellationToken cancellationToken)
    {
        var extraction = string.IsNullOrWhiteSpace(runId)
            ? await _audioExtractionCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false)
            : await _audioExtractionCatalog.GetAsync(runId, cancellationToken).ConfigureAwait(false);
        if (extraction is not null && string.Equals(extraction.SourceId, sourceId, StringComparison.Ordinal))
            return extraction;

        throw new InvalidOperationException(
            string.IsNullOrWhiteSpace(runId)
                ? "This stage requires a completed Extract result. Run Extract first."
                : $"The requested Extract result '{runId}' is no longer available.");
    }

    private async Task<SpeechDetectionRecord> RequireVadAsync(
        string sourceId,
        string? runId,
        CancellationToken cancellationToken)
    {
        var vad = string.IsNullOrWhiteSpace(runId)
            ? await _speechIntervalCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false)
            : await _speechIntervalCatalog.GetAsync(runId, cancellationToken).ConfigureAwait(false);
        if (vad is null || !string.Equals(vad.SourceId, sourceId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(runId)
                    ? "This stage requires a completed Vad result. Run Vad first."
                    : $"The requested Vad result '{runId}' is no longer available.");
        }
        return vad;
    }

    private static PipelineRunResult CreateRunResult(
        string runId,
        SourceMedia source,
        IReadOnlyList<PipelineStageResult> stages) => new()
    {
        RunId = runId,
        Source = source,
        Status = WorkerStatus.Completed,
        Stages = stages,
        Segments = Array.Empty<VoiceSegment>(),
    };

    private static void AddSkippedStages(ICollection<PipelineStageResult> stages)
    {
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
