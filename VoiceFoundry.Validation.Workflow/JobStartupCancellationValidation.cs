using Microsoft.Extensions.DependencyInjection;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;
using VoiceFoundry.Hosting.Pipeline;

namespace VoiceFoundry.Validation.Workflow;

internal static partial class Program
{
    private static async Task VerifyJobStartupCancellationAsync(string root, FixtureAssets assets, bool cancellationWins)
    {
        var directory = Path.Combine(root, cancellationWins ? "cancel-before-claim" : "claim-before-cancel");
        await using var services = BuildServices(Path.Combine(directory, "jobs.sqlite"), directory, assets, blockVad: true);
        var source = new SourceMedia { Id = "race-source", Path = assets.AudioPath };
        await services.GetRequiredService<ISourceCatalog>().UpsertAsync(source);
        var jobs = services.GetRequiredService<IPipelineJobCatalog>();
        var paused = new PausedQueuedReadCatalog(jobs);
        using var manager = ActivatorUtilities.CreateInstance<PipelineJobManager>(services, paused);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = deadline.Token;
        var job = cancellationWins
            ? await manager.QueueStageAsync(source.Id, PipelineStage.Extract, cancellationToken: token)
            : await manager.QueueAsync(source.Id, token);
        try
        {
            DateTimeOffset? startedAt = null;
            // Hold one caller's Queued snapshot while the other caller changes the durable row.
            if (cancellationWins)
            {
                await manager.StartAsync(token);
                await paused.Read.Task.WaitAsync(token);
                var cancelled = await manager.CancelAsync(job.JobId, token);
                Assert(cancelled is { Status: PipelineJobStatus.Cancelled, StartedAt: null }, "Queued cancellation was not accepted.");
                paused.Resume.TrySetResult();
            }
            else
            {
                var cancellation = manager.CancelAsync(job.JobId, token);
                await paused.Read.Task.WaitAsync(token);
                await manager.StartAsync(token);
                PipelineJobRecord? running;
                while ((running = await jobs.GetAsync(job.JobId, token))?.CurrentStage != PipelineStage.Vad)
                    await Task.Delay(10, token);
                startedAt = running.StartedAt;
                paused.Resume.TrySetResult();
                var requested = await cancellation.WaitAsync(token);
                Assert(requested is { Status: PipelineJobStatus.Running, StartedAt: not null },
                    "Cancellation reported a queued cancellation after the worker had already started.");
            }

            // This serial worker finishing the next job proves it has handled the resumed caller.
            var next = await manager.QueueStageAsync(source.Id, PipelineStage.Extract, cancellationToken: token);
            while ((await jobs.GetAsync(next.JobId, token))?.Status != PipelineJobStatus.Completed)
                await Task.Delay(10, token);
            var stored = await jobs.GetAsync(job.JobId, token);
            Assert(stored is { Status: PipelineJobStatus.Cancelled, FinishedAt: not null, CurrentStage: null, Result: null } &&
                stored.StartedAt == startedAt, "Startup overwrote cancellation or lost the job's actual start time.");
            var extraction = await services.GetRequiredService<IAudioExtractionCatalog>().GetAsync(job.JobId, token);
            if (cancellationWins)
                Assert(extraction is null && !Directory.Exists(Path.Combine(directory, job.JobId)), "A cancelled queued job produced extraction output.");
            else
                Assert(extraction is not null, "Cancelling the running job lost its completed extraction.");
            Assert((await jobs.ListRecoverableAsync(token)).Count == 0, "Recovery still sees a terminal job as queued or running.");
        }
        finally
        {
            paused.Resume.TrySetResult();
            await manager.StopAsync(CancellationToken.None);
        }
    }

    private sealed class PausedQueuedReadCatalog(IPipelineJobCatalog inner) : IPipelineJobCatalog
    {
        public TaskCompletionSource Read { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PipelineJobRecord?> GetAsync(string jobId, CancellationToken cancellationToken = default)
        {
            var job = await inner.GetAsync(jobId, cancellationToken);
            if (job?.Status == PipelineJobStatus.Queued && Read.TrySetResult())
                await Resume.Task.WaitAsync(cancellationToken);
            return job;
        }

        public Task<IReadOnlyList<PipelineJobRecord>> ListAsync(CancellationToken cancellationToken = default) =>
            inner.ListAsync(cancellationToken);
        public Task<IReadOnlyList<PipelineJobRecord>> ListRecoverableAsync(CancellationToken cancellationToken = default) =>
            inner.ListRecoverableAsync(cancellationToken);
        public Task UpsertAsync(PipelineJobRecord job, CancellationToken cancellationToken = default) =>
            inner.UpsertAsync(job, cancellationToken);
        public Task<bool> TryTransitionQueuedAsync(PipelineJobRecord job, CancellationToken cancellationToken = default) =>
            inner.TryTransitionQueuedAsync(job, cancellationToken);
        public Task<PipelineJobDeletionResult> DeleteAsync(string jobId, bool removeRelatedSegments, CancellationToken cancellationToken = default) =>
            inner.DeleteAsync(jobId, removeRelatedSegments, cancellationToken);
    }
}
