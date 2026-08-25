using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using VoiceFoundry.Application.Management;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Hosting.Pipeline;

/// <summary>Owns the durable queue and serial execution of management pipeline jobs.</summary>
public sealed class PipelineJobManager : BackgroundService, IPipelineJobService
{
    private readonly ISourceCatalog _sourceCatalog;
    private readonly IPipelineJobCatalog _jobCatalog;
    private readonly IAudioExtractionCatalog _audioExtractionCatalog;
    private readonly ISpeechIntervalCatalog _speechIntervalCatalog;
    private readonly AvailablePipelineExecutor _executor;
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new();

    public PipelineJobManager(
        ISourceCatalog sourceCatalog,
        IPipelineJobCatalog jobCatalog,
        IAudioExtractionCatalog audioExtractionCatalog,
        ISpeechIntervalCatalog speechIntervalCatalog,
        AvailablePipelineExecutor executor)
    {
        _sourceCatalog = sourceCatalog;
        _jobCatalog = jobCatalog;
        _audioExtractionCatalog = audioExtractionCatalog;
        _speechIntervalCatalog = speechIntervalCatalog;
        _executor = executor;
    }

    public async Task<PipelineJobRecord> QueueAsync(
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        var source = await _sourceCatalog.GetAsync(sourceId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Source '{sourceId}' was not found.");

        var now = DateTimeOffset.UtcNow;
        var job = new PipelineJobRecord
        {
            JobId = Guid.NewGuid().ToString("N"),
            SourceId = source.Id,
            Profile = AvailablePipelineExecutor.Profile,
            Status = PipelineJobStatus.Queued,
            QueuedAt = now,
            UpdatedAt = now,
            Message = "Waiting for the development pipeline worker.",
        };
        await _jobCatalog.UpsertAsync(job, cancellationToken).ConfigureAwait(false);
        await _queue.Writer.WriteAsync(job.JobId, cancellationToken).ConfigureAwait(false);
        return job;
    }

    public async Task<PipelineJobRecord> QueueStageAsync(
        string sourceId,
        PipelineStage stage,
        string? parentJobId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        var source = await _sourceCatalog.GetAsync(sourceId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Source '{sourceId}' was not found.");

        var inputRunId = await ResolveLatestInputRunIdAsync(source.Id, stage, cancellationToken).ConfigureAwait(false);
        return await QueueStageRecordAsync(
            source,
            stage,
            parentJobId,
            inputRunId,
            "latest compatible upstream result",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<PipelineJobRecord?> QueueNextStageAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var current = await _jobCatalog.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return null;

        var currentStage = GetSingleCompletedStage(current);
        var nextStage = currentStage switch
        {
            PipelineStage.Extract => PipelineStage.Vad,
            PipelineStage.Vad => PipelineStage.Diarize,
            _ => throw new InvalidOperationException(
                "This job has no next stage in the available management profile."),
        };
        var source = await _sourceCatalog.GetAsync(current.SourceId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Source '{current.SourceId}' was not found.");
        var inputRunId = current.Result?.RunId
            ?? throw new InvalidOperationException("The current job has no persisted result to use as stage input.");
        await ValidateStageInputAsync(source.Id, nextStage, inputRunId, cancellationToken).ConfigureAwait(false);
        return await QueueStageRecordAsync(
            source,
            nextStage,
            current.JobId,
            inputRunId,
            $"current {currentStage} result ({inputRunId})",
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<PipelineJobRecord> QueueStageRecordAsync(
        SourceMedia source,
        PipelineStage stage,
        string? parentJobId,
        string? inputRunId,
        string inputDescription,
        CancellationToken cancellationToken)
    {
        if (stage is not (PipelineStage.Extract or PipelineStage.Vad or PipelineStage.Diarize))
        {
            throw new InvalidOperationException(
                $"Stage '{stage}' is not available in the '{AvailablePipelineExecutor.Profile}' management profile.");
        }

        var now = DateTimeOffset.UtcNow;
        var job = new PipelineJobRecord
        {
            JobId = Guid.NewGuid().ToString("N"),
            SourceId = source.Id,
            Profile = AvailablePipelineExecutor.Profile,
            RequestedStage = stage,
            ParentJobId = parentJobId,
            InputRunId = inputRunId,
            Status = PipelineJobStatus.Queued,
            QueuedAt = now,
            UpdatedAt = now,
            Message = $"Waiting to run {stage} from the {inputDescription}.",
        };
        await _jobCatalog.UpsertAsync(job, cancellationToken).ConfigureAwait(false);
        await _queue.Writer.WriteAsync(job.JobId, cancellationToken).ConfigureAwait(false);
        return job;
    }

    public async Task<PipelineJobRecord?> CancelAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var job = await _jobCatalog.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
            return null;

        if (job.Status == PipelineJobStatus.Queued)
        {
            var cancelled = job with
            {
                Status = PipelineJobStatus.Cancelled,
                FinishedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                Message = "Cancelled before execution started.",
            };
            await _jobCatalog.UpsertAsync(cancelled, cancellationToken).ConfigureAwait(false);
            return cancelled;
        }

        if (job.Status == PipelineJobStatus.Running && _active.TryGetValue(jobId, out var source))
        {
            source.Cancel();
            return job with
            {
                UpdatedAt = DateTimeOffset.UtcNow,
                Message = "Cancellation requested.",
            };
        }

        return job;
    }

    public async Task<bool> DeleteAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var job = await _jobCatalog.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
            return false;

        if (job.Status is PipelineJobStatus.Queued or PipelineJobStatus.Running)
        {
            throw new InvalidOperationException(
                "Queued or running jobs cannot be removed. Cancel the job and remove it after it reaches a terminal state.");
        }

        return await _jobCatalog.DeleteAsync(jobId, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var queued = await _jobCatalog.ListQueuedAsync(stoppingToken).ConfigureAwait(false);
        foreach (var job in queued)
            await _queue.Writer.WriteAsync(job.JobId, stoppingToken).ConfigureAwait(false);

        await foreach (var jobId in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            await RunJobAsync(jobId, stoppingToken).ConfigureAwait(false);
    }

    private async Task RunJobAsync(string jobId, CancellationToken stoppingToken)
    {
        var job = await _jobCatalog.GetAsync(jobId, stoppingToken).ConfigureAwait(false);
        if (job is null || job.Status != PipelineJobStatus.Queued)
            return;

        var source = await _sourceCatalog.GetAsync(job.SourceId, stoppingToken).ConfigureAwait(false);
        if (source is null)
        {
            await SaveFailureAsync(job, $"Source '{job.SourceId}' was not found.", stoppingToken).ConfigureAwait(false);
            return;
        }

        using var jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        _active[jobId] = jobCancellation;
        try
        {
            var started = job with
            {
                Status = PipelineJobStatus.Running,
                StartedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                CurrentStage = job.RequestedStage ?? PipelineStage.Extract,
                Message = "Pipeline execution started.",
            };
            await _jobCatalog.UpsertAsync(started, stoppingToken).ConfigureAwait(false);

            var result = job.RequestedStage is { } requestedStage
                ? await _executor.ExecuteStageAsync(
                    source,
                    job.JobId,
                    requestedStage,
                    job.InputRunId,
                    stage => UpdateProgressAsync(job.JobId, stage, jobCancellation.Token),
                    jobCancellation.Token).ConfigureAwait(false)
                : await _executor.ExecuteAsync(
                    source,
                    job.JobId,
                    stage => UpdateProgressAsync(job.JobId, stage, jobCancellation.Token),
                    jobCancellation.Token).ConfigureAwait(false);

            var completed = started with
            {
                Status = PipelineJobStatus.Completed,
                FinishedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                CurrentStage = null,
                Message = job.RequestedStage is { } completedStage
                    ? $"{completedStage} rerun completed from its persisted upstream result."
                    : "Development pipeline completed through diarization.",
                Result = result,
            };
            await _jobCatalog.UpsertAsync(completed, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (jobCancellation.IsCancellationRequested)
        {
            var cancelled = job with
            {
                Status = PipelineJobStatus.Cancelled,
                StartedAt = job.StartedAt ?? DateTimeOffset.UtcNow,
                FinishedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                CurrentStage = null,
                Message = "Pipeline execution was cancelled.",
            };
            await _jobCatalog.UpsertAsync(cancelled, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            await SaveFailureAsync(job, exception.Message, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _active.TryRemove(jobId, out _);
        }
    }

    private async Task<string?> ResolveLatestInputRunIdAsync(
        string sourceId,
        PipelineStage stage,
        CancellationToken cancellationToken)
    {
        var inputRunId = stage switch
        {
            PipelineStage.Extract => null,
            PipelineStage.Vad => (await _audioExtractionCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false))?.RunId
                ?? throw new InvalidOperationException("Run Extract before running Vad."),
            PipelineStage.Diarize => await GetDiarizationInputRunIdAsync(sourceId, cancellationToken).ConfigureAwait(false),
            _ => throw new InvalidOperationException(
                $"Stage '{stage}' is not available in the '{AvailablePipelineExecutor.Profile}' management profile."),
        };
        await ValidateStageInputAsync(sourceId, stage, inputRunId, cancellationToken).ConfigureAwait(false);
        return inputRunId;
    }

    private async Task ValidateStageInputAsync(
        string sourceId,
        PipelineStage stage,
        string? inputRunId,
        CancellationToken cancellationToken)
    {
        if (stage == PipelineStage.Extract)
            return;

        if (stage == PipelineStage.Vad)
        {
            var extraction = string.IsNullOrWhiteSpace(inputRunId)
                ? null
                : await _audioExtractionCatalog.GetAsync(inputRunId, cancellationToken).ConfigureAwait(false);
            if (extraction is null || !string.Equals(extraction.SourceId, sourceId, StringComparison.Ordinal))
                throw new InvalidOperationException("Run Extract before running Vad.");
            return;
        }

        if (stage == PipelineStage.Diarize)
        {
            var vad = string.IsNullOrWhiteSpace(inputRunId)
                ? null
                : await _speechIntervalCatalog.GetAsync(inputRunId, cancellationToken).ConfigureAwait(false);
            if (vad is null || !string.Equals(vad.SourceId, sourceId, StringComparison.Ordinal))
                throw new InvalidOperationException("Run Vad before running Diarize.");
            if (!string.IsNullOrWhiteSpace(vad.InputRunId))
            {
                var extraction = await _audioExtractionCatalog.GetAsync(vad.InputRunId, cancellationToken).ConfigureAwait(false);
                if (extraction is null || !string.Equals(extraction.SourceId, sourceId, StringComparison.Ordinal))
                    throw new InvalidOperationException("The selected Vad result has no available Extract result.");
            }
        }
    }

    private static PipelineStage GetSingleCompletedStage(PipelineJobRecord job)
    {
        if (job.Status != PipelineJobStatus.Completed || job.Result is null)
            throw new InvalidOperationException("The current job must be completed before running its next stage.");

        var stages = job.Result.Stages
            .Where(stage => stage.Stage is PipelineStage.Extract or PipelineStage.Vad or PipelineStage.Diarize)
            .Where(stage => stage.Status == WorkerStatus.Completed)
            .ToArray();
        var currentStage = job.RequestedStage ?? (stages.Length == 1 ? stages[0].Stage : null);
        if (currentStage is null || stages.All(stage => stage.Stage != currentStage))
            throw new InvalidOperationException("The current job does not identify one completed stage for next-stage execution.");
        return currentStage.Value;
    }

    private async Task<string> GetDiarizationInputRunIdAsync(
        string sourceId,
        CancellationToken cancellationToken)
    {
        var extraction = await _audioExtractionCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Run Extract before rerunning Diarize.");
        var vad = await _speechIntervalCatalog.GetLatestBySourceAsync(sourceId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Run Vad before rerunning Diarize.");
        if (!string.IsNullOrWhiteSpace(vad.InputRunId) && !string.Equals(vad.InputRunId, extraction.RunId, StringComparison.Ordinal))
            throw new InvalidOperationException("The latest Vad result is based on an older Extract result. Rerun Vad before Diarize.");
        return vad.RunId;
    }

    private async Task UpdateProgressAsync(
        string jobId,
        PipelineStage stage,
        CancellationToken cancellationToken)
    {
        var current = await _jobCatalog.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (current is null)
            return;

        await _jobCatalog.UpsertAsync(
            current with
            {
                CurrentStage = stage,
                UpdatedAt = DateTimeOffset.UtcNow,
                Message = $"Running {stage}.",
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task SaveFailureAsync(
        PipelineJobRecord job,
        string message,
        CancellationToken cancellationToken)
    {
        var failed = job with
        {
            Status = PipelineJobStatus.Failed,
            FinishedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            CurrentStage = null,
            Message = message,
        };
        await _jobCatalog.UpsertAsync(failed, cancellationToken).ConfigureAwait(false);
    }
}
