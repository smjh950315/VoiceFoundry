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
    private readonly AvailablePipelineExecutor _executor;
    private readonly PipelineJobDiarizationConfigurationFactory _configurationFactory;
    private readonly IDiarizationExecutionProfileReadinessService _diarizationReadiness;
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new();

    public PipelineJobManager(
        ISourceCatalog sourceCatalog,
        IPipelineJobCatalog jobCatalog,
        AvailablePipelineExecutor executor,
        PipelineJobDiarizationConfigurationFactory configurationFactory,
        IDiarizationExecutionProfileReadinessService diarizationReadiness)
    {
        _sourceCatalog = sourceCatalog;
        _jobCatalog = jobCatalog;
        _executor = executor;
        _configurationFactory = configurationFactory;
        _diarizationReadiness = diarizationReadiness;
    }

    public async Task<PipelineJobRecord> QueueAsync(
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        return await QueueAsyncCore(
            sourceId,
            _configurationFactory.Create(),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<PipelineJobRecord> QueueAsync(
        string sourceId,
        PipelineJobDiarizationOptions diarization,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diarization);
        return await QueueAsyncCore(
            sourceId,
            _configurationFactory.Create(diarization),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<PipelineJobRecord> QueueAsyncCore(
        string sourceId,
        PipelineJobDiarizationConfiguration diarization,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        var source = await _sourceCatalog.GetAsync(sourceId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Source '{sourceId}' was not found.");
        if (_executor.GetAutomaticCompletionStage() >= PipelineStage.Diarize)
            await EnsureDiarizationReadyAsync(diarization, cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        var job = new PipelineJobRecord
        {
            JobId = Guid.NewGuid().ToString("N"),
            SourceId = source.Id,
            Profile = AvailablePipelineExecutor.Profile,
            DiarizationConfiguration = diarization,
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

        var inputRunId = await _executor.ResolveLatestInputRunIdAsync(source.Id, stage, cancellationToken).ConfigureAwait(false);
        var diarization = await ResolveDiarizationConfigurationAsync(parentJobId, source.Id, cancellationToken).ConfigureAwait(false);
        return await QueueStageRecordAsync(
            source,
            stage,
            parentJobId,
            inputRunId,
            "latest compatible upstream result",
            diarization,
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

        var currentStage = _executor.GetCompletedStageForContinuation(current)
            ?? throw new InvalidOperationException("The current job does not identify a completed stage for next-stage execution.");
        var nextStage = _executor.GetNextStage(currentStage)
            ?? throw new InvalidOperationException("This job has no configured next stage in the management profile.");
        var source = await _sourceCatalog.GetAsync(current.SourceId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Source '{current.SourceId}' was not found.");
        var inputRunId = current.Result?.RunId
            ?? throw new InvalidOperationException("The current job has no persisted result to use as stage input.");
        await _executor.ValidateStageInputAsync(source.Id, nextStage, inputRunId, cancellationToken).ConfigureAwait(false);
        return await QueueStageRecordAsync(
            source,
            nextStage,
            current.JobId,
            inputRunId,
            $"current {currentStage} result ({inputRunId})",
            current.DiarizationConfiguration ?? _configurationFactory.Create(),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<PipelineJobRecord> QueueStageRecordAsync(
        SourceMedia source,
        PipelineStage stage,
        string? parentJobId,
        string? inputRunId,
        string inputDescription,
        PipelineJobDiarizationConfiguration diarization,
        CancellationToken cancellationToken)
    {
        if (!_executor.IsStageConfigured(stage))
        {
            throw new InvalidOperationException(
                $"Stage '{stage}' is not available in the '{AvailablePipelineExecutor.Profile}' management profile.");
        }
        if (stage == PipelineStage.Diarize)
            await EnsureDiarizationReadyAsync(diarization, cancellationToken).ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow;
        var job = new PipelineJobRecord
        {
            JobId = Guid.NewGuid().ToString("N"),
            SourceId = source.Id,
            Profile = AvailablePipelineExecutor.Profile,
            DiarizationConfiguration = diarization,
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

    private async Task EnsureDiarizationReadyAsync(
        PipelineJobDiarizationConfiguration configuration,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(configuration.Backend, "community1_onnx", StringComparison.OrdinalIgnoreCase))
            return;

        var readiness = await _diarizationReadiness.CheckAsync(configuration, cancellationToken).ConfigureAwait(false);
        if (!readiness.Ready)
        {
            throw new InvalidOperationException(
                $"M4 execution profile '{readiness.Id}' is not ready: {readiness.Message}");
        }
    }

    public async Task<PipelineJobRecord?> CancelAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var job = await _jobCatalog.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job?.Status == PipelineJobStatus.Queued)
        {
            var now = DateTimeOffset.UtcNow;
            var cancelled = job with
            {
                Status = PipelineJobStatus.Cancelled,
                FinishedAt = now,
                UpdatedAt = now,
                Message = "Cancelled before execution started.",
            };
            if (await _jobCatalog.TryTransitionQueuedAsync(cancelled, cancellationToken).ConfigureAwait(false))
                return cancelled;
            job = await _jobCatalog.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        }

        if (job?.Status == PipelineJobStatus.Running)
        {
            if (_active.TryGetValue(jobId, out var source))
            {
                try
                {
                    source.Cancel();
                    return job with { UpdatedAt = DateTimeOffset.UtcNow, Message = "Cancellation requested." };
                }
                catch (ObjectDisposedException)
                {
                    // The worker finished and released its token after the registry lookup.
                }
            }
            return await _jobCatalog.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        }

        return job;
    }

    public async Task<PipelineJobDeletionResult> DeleteAsync(
        string jobId,
        bool removeRelatedSegments = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        var job = await _jobCatalog.GetAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
            return new PipelineJobDeletionResult();

        if (job.Status is PipelineJobStatus.Queued or PipelineJobStatus.Running)
        {
            throw new InvalidOperationException(
                "Queued or running jobs cannot be removed. Cancel the job and remove it after it reaches a terminal state.");
        }

        return await _jobCatalog.DeleteAsync(jobId, removeRelatedSegments, cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var recoverable = await _jobCatalog.ListRecoverableAsync(stoppingToken).ConfigureAwait(false);
        foreach (var job in recoverable)
        {
            if (job.Status == PipelineJobStatus.Running)
            {
                var interrupted = job with
                {
                    Status = PipelineJobStatus.Failed,
                    FinishedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow,
                    CurrentStage = null,
                    Message = "Pipeline execution was interrupted by a previous process shutdown. Queue a new job to retry safely.",
                };
                await _jobCatalog.UpsertAsync(interrupted, stoppingToken).ConfigureAwait(false);
                continue;
            }

            await _queue.Writer.WriteAsync(job.JobId, stoppingToken).ConfigureAwait(false);
        }

        await foreach (var jobId in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            await RunJobAsync(jobId, stoppingToken).ConfigureAwait(false);
    }

    private async Task RunJobAsync(string jobId, CancellationToken stoppingToken)
    {
        var job = await _jobCatalog.GetAsync(jobId, stoppingToken).ConfigureAwait(false);
        if (job is null || job.Status != PipelineJobStatus.Queued)
            return;

        using var jobCancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var jobToken = jobCancellation.Token;
        // A caller observing Running must already be able to signal this worker.
        _active[jobId] = jobCancellation;
        try
        {
            var source = await _sourceCatalog.GetAsync(job.SourceId, stoppingToken).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"Source '{job.SourceId}' was not found.");
            var now = DateTimeOffset.UtcNow;
            var started = job with
            {
                Status = PipelineJobStatus.Running,
                StartedAt = now,
                UpdatedAt = now,
                CurrentStage = job.RequestedStage ?? PipelineStage.Extract,
                Message = "Pipeline execution started.",
            };
            if (!await _jobCatalog.TryTransitionQueuedAsync(started, stoppingToken).ConfigureAwait(false))
                return;
            job = started;
            var result = job.RequestedStage is { } requestedStage
                ? await _executor.ExecuteStageAsync(
                    source,
                    job.JobId,
                    requestedStage,
                    job.InputRunId,
                    stage => UpdateProgressAsync(job.JobId, stage, jobToken),
                    job.DiarizationConfiguration,
                    jobToken).ConfigureAwait(false)
                : await _executor.ExecuteAsync(
                    source,
                    job.JobId,
                    stage => UpdateProgressAsync(job.JobId, stage, jobToken),
                    job.DiarizationConfiguration,
                    jobToken).ConfigureAwait(false);

            var completed = job with
            {
                Status = PipelineJobStatus.Completed,
                FinishedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
                CurrentStage = null,
                Message = job.RequestedStage is { } completedStage
                    ? $"{completedStage} rerun completed from its persisted upstream result."
                    : $"Configured pipeline completed through {_executor.GetAutomaticCompletionStage()}.",
                Result = result,
            };
            await _jobCatalog.UpsertAsync(completed, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (jobToken.IsCancellationRequested)
        {
            if (job.Status == PipelineJobStatus.Queued)
                return; // Host shutdown before the claim leaves the job available for recovery.
            var cancelled = job with
            {
                Status = PipelineJobStatus.Cancelled,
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

    private async Task<PipelineJobDiarizationConfiguration> ResolveDiarizationConfigurationAsync(
        string? parentJobId,
        string sourceId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(parentJobId))
            return _configurationFactory.Create();

        var parent = await _jobCatalog.GetAsync(parentJobId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Parent job '{parentJobId}' was not found.");
        if (!string.Equals(parent.SourceId, sourceId, StringComparison.Ordinal))
            throw new InvalidOperationException("A stage rerun cannot use a parent job from another source.");
        return parent.DiarizationConfiguration ?? _configurationFactory.Create();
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
        if (job.Status == PipelineJobStatus.Queued)
            await _jobCatalog.TryTransitionQueuedAsync(failed, cancellationToken).ConfigureAwait(false);
        else
            await _jobCatalog.UpsertAsync(failed, cancellationToken).ConfigureAwait(false);
    }
}
