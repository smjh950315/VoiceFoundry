using Microsoft.Data.Sqlite;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed source catalog.</summary>
public sealed class SqliteSourceCatalog : ISourceCatalog
{
    private static readonly string[] SourceMetadataTables =
    [
        "audio_extractions",
        "vad_runs",
        "audio_separations",
        "diarization_runs",
        "speaker_identification_runs",
        "transcription_runs",
        "alignment_runs",
        "quality_runs",
        "pipeline_jobs",
    ];

    private readonly SqliteCatalogStore _store;

    public SqliteSourceCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<SourceMedia?> GetAsync(
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM sources WHERE source_id = $source_id;";
        command.Parameters.AddWithValue("$source_id", sourceId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<SourceMedia>(json) : null;
    }

    public async Task<IReadOnlyList<SourceMedia>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM sources ORDER BY source_id;";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var sources = new List<SourceMedia>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            sources.Add(SqliteCatalogStore.Deserialize<SourceMedia>(reader.GetString(0)));
        return sources;
    }

    public async Task UpsertAsync(
        SourceMedia source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.Id);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sources(source_id, payload_json)
            VALUES ($source_id, $payload_json)
            ON CONFLICT(source_id) DO UPDATE SET payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$source_id", source.Id);
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(source));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<SourceDeletionResult> DeleteAsync(
        string sourceId,
        bool removeRelatedData,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);

        await using (var activeJobCommand = connection.CreateCommand())
        {
            activeJobCommand.Transaction = transaction;
            activeJobCommand.CommandText = """
                SELECT COUNT(*)
                FROM pipeline_jobs
                WHERE source_id = $source_id AND status IN ($queued, $running);
                """;
            activeJobCommand.Parameters.AddWithValue("$source_id", sourceId);
            activeJobCommand.Parameters.AddWithValue("$queued", PipelineJobStatus.Queued.ToString());
            activeJobCommand.Parameters.AddWithValue("$running", PipelineJobStatus.Running.ToString());
            var activeJobCount = Convert.ToInt32(
                await activeJobCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                System.Globalization.CultureInfo.InvariantCulture);
            if (activeJobCount > 0)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                throw new InvalidOperationException(
                    $"Source '{sourceId}' cannot be removed while it has queued or running jobs.");
            }
        }

        await using var deleteSource = connection.CreateCommand();
        deleteSource.Transaction = transaction;
        deleteSource.CommandText = "DELETE FROM sources WHERE source_id = $source_id;";
        deleteSource.Parameters.AddWithValue("$source_id", sourceId);
        var sourceRemoved = await deleteSource.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        if (!sourceRemoved)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return new SourceDeletionResult();
        }

        var removedSegmentCount = 0;
        var removedMetadataCount = 0;
        if (removeRelatedData)
        {
            removedSegmentCount = await DeleteBySourceAsync(
                connection,
                transaction,
                "segments",
                sourceId,
                cancellationToken).ConfigureAwait(false);

            foreach (var table in SourceMetadataTables)
            {
                removedMetadataCount += await DeleteBySourceAsync(
                    connection,
                    transaction,
                    table,
                    sourceId,
                    cancellationToken).ConfigureAwait(false);
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new SourceDeletionResult
        {
            SourceRemoved = true,
            RemovedSegmentCount = removedSegmentCount,
            RemovedMetadataCount = removedMetadataCount,
        };
    }

    private static async Task<int> DeleteBySourceAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string sourceId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"DELETE FROM {table} WHERE source_id = $source_id;";
        command.Parameters.AddWithValue("$source_id", sourceId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
