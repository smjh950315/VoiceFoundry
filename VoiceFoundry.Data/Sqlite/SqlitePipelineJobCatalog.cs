using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed pipeline job catalog.</summary>
public sealed class SqlitePipelineJobCatalog : IPipelineJobCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqlitePipelineJobCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<PipelineJobRecord?> GetAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM pipeline_jobs WHERE job_id = $job_id;";
        command.Parameters.AddWithValue("$job_id", jobId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<PipelineJobRecord>(json) : null;
    }

    public async Task<IReadOnlyList<PipelineJobRecord>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM pipeline_jobs ORDER BY queued_at DESC, job_id DESC;";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var jobs = new List<PipelineJobRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            jobs.Add(SqliteCatalogStore.Deserialize<PipelineJobRecord>(reader.GetString(0)));
        return jobs;
    }

    public async Task<IReadOnlyList<PipelineJobRecord>> ListRecoverableAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM pipeline_jobs WHERE status IN ($queued, $running) ORDER BY queued_at, job_id;";
        command.Parameters.AddWithValue("$queued", PipelineJobStatus.Queued.ToString());
        command.Parameters.AddWithValue("$running", PipelineJobStatus.Running.ToString());

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var jobs = new List<PipelineJobRecord>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            jobs.Add(SqliteCatalogStore.Deserialize<PipelineJobRecord>(reader.GetString(0)));
        return jobs;
    }

    public async Task UpsertAsync(
        PipelineJobRecord job,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentException.ThrowIfNullOrWhiteSpace(job.JobId);
        ArgumentException.ThrowIfNullOrWhiteSpace(job.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(job.Profile);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO pipeline_jobs(job_id, source_id, status, queued_at, updated_at, payload_json)
            VALUES ($job_id, $source_id, $status, $queued_at, $updated_at, $payload_json)
            ON CONFLICT(job_id) DO UPDATE SET
                source_id = excluded.source_id,
                status = excluded.status,
                queued_at = excluded.queued_at,
                updated_at = excluded.updated_at,
                payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$job_id", job.JobId);
        command.Parameters.AddWithValue("$source_id", job.SourceId);
        command.Parameters.AddWithValue("$status", job.Status.ToString());
        command.Parameters.AddWithValue("$queued_at", job.QueuedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$updated_at", job.UpdatedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(job));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> TryTransitionQueuedAsync(PipelineJobRecord job, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentException.ThrowIfNullOrWhiteSpace(job.JobId);
        if (job.Status is not (PipelineJobStatus.Running or PipelineJobStatus.Cancelled or PipelineJobStatus.Failed))
            throw new ArgumentException("A queued job can be claimed, cancelled, or failed during startup.", nameof(job));

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE pipeline_jobs SET status = $status, updated_at = $updated_at, payload_json = $payload_json
            WHERE job_id = $job_id AND status = $queued;
            """;
        command.Parameters.AddWithValue("$job_id", job.JobId);
        command.Parameters.AddWithValue("$queued", PipelineJobStatus.Queued.ToString());
        command.Parameters.AddWithValue("$status", job.Status.ToString());
        command.Parameters.AddWithValue("$updated_at", job.UpdatedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(job));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task<PipelineJobDeletionResult> DeleteAsync(
        string jobId,
        bool removeRelatedSegments,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        await using var deleteJob = connection.CreateCommand();
        deleteJob.Transaction = transaction;
        deleteJob.CommandText = "DELETE FROM pipeline_jobs WHERE job_id = $job_id;";
        deleteJob.Parameters.AddWithValue("$job_id", jobId);
        var jobRemoved = await deleteJob.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        if (!jobRemoved)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new PipelineJobDeletionResult();
        }

        var removedSegmentCount = 0;
        if (removeRelatedSegments)
        {
            await using var deleteSegments = connection.CreateCommand();
            deleteSegments.Transaction = transaction;
            deleteSegments.CommandText = "DELETE FROM segments WHERE pipeline_run_id = $job_id;";
            deleteSegments.Parameters.AddWithValue("$job_id", jobId);
            removedSegmentCount = await deleteSegments.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new PipelineJobDeletionResult
        {
            JobRemoved = true,
            RemovedSegmentCount = removedSegmentCount,
        };
    }
}
