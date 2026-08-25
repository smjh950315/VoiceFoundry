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
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _active = new();

    public PipelineJobManager(
        ISourceCatalog sourceCatalog,
        IPipelineJobCatalog jobCatalog,
        AvailablePipelineExecutor executor)
    {
        _sourceCatalog = sourceCatalog;
        _jobCatalog = jobCatalog;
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
                CurrentStage = PipelineStage.Extract,
                Message = "Pipeline execution started.",
            };
            await _jobCatalog.UpsertAsync(started, stoppingToken).ConfigureAwait(false);

            var result = await _executor.ExecuteAsync(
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
                Message = "Development pipeline completed through diarization.",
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
