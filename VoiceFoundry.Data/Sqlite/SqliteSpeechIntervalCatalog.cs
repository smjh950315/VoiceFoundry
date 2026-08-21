using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed voice-activity detection catalog.</summary>
public sealed class SqliteSpeechIntervalCatalog : ISpeechIntervalCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqliteSpeechIntervalCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<SpeechDetectionRecord?> GetAsync(
        string runId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM vad_runs WHERE run_id = $run_id;";
        command.Parameters.AddWithValue("$run_id", runId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<SpeechDetectionRecord>(json) : null;
    }

    public async Task<SpeechDetectionRecord?> GetLatestBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json
            FROM vad_runs
            WHERE source_id = $source_id
            ORDER BY completed_at DESC, run_id DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<SpeechDetectionRecord>(json) : null;
    }

    public async Task UpsertAsync(
        SpeechDetectionRecord detection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(detection);
        ArgumentException.ThrowIfNullOrWhiteSpace(detection.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(detection.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(detection.OutputPath);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO vad_runs(run_id, source_id, completed_at, payload_json)
            VALUES ($run_id, $source_id, $completed_at, $payload_json)
            ON CONFLICT(run_id) DO UPDATE SET
                source_id = excluded.source_id,
                completed_at = excluded.completed_at,
                payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$run_id", detection.RunId);
        command.Parameters.AddWithValue("$source_id", detection.SourceId);
        command.Parameters.AddWithValue("$completed_at", detection.CompletedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(detection));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
