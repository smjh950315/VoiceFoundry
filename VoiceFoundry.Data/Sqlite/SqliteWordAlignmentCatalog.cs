using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed word-alignment result catalog.</summary>
public sealed class SqliteWordAlignmentCatalog : IWordAlignmentCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqliteWordAlignmentCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<WordAlignmentRecord?> GetAsync(string runId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM alignment_runs WHERE run_id = $run_id;";
        command.Parameters.AddWithValue("$run_id", runId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<WordAlignmentRecord>(json) : null;
    }

    public async Task<WordAlignmentRecord?> GetLatestBySourceAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json FROM alignment_runs
            WHERE source_id = $source_id
            ORDER BY completed_at DESC, run_id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<WordAlignmentRecord>(json) : null;
    }

    public async Task UpsertAsync(WordAlignmentRecord alignment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(alignment);
        ArgumentException.ThrowIfNullOrWhiteSpace(alignment.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(alignment.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(alignment.InputRunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(alignment.Backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(alignment.InputAudioPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(alignment.OutputPath);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO alignment_runs(run_id, source_id, input_run_id, completed_at, payload_json)
            VALUES ($run_id, $source_id, $input_run_id, $completed_at, $payload_json)
            ON CONFLICT(run_id) DO UPDATE SET
                source_id = excluded.source_id,
                input_run_id = excluded.input_run_id,
                completed_at = excluded.completed_at,
                payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$run_id", alignment.RunId);
        command.Parameters.AddWithValue("$source_id", alignment.SourceId);
        command.Parameters.AddWithValue("$input_run_id", alignment.InputRunId);
        command.Parameters.AddWithValue("$completed_at", alignment.CompletedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(alignment));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
