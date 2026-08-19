using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed audio-extraction result catalog.</summary>
public sealed class SqliteAudioExtractionCatalog : IAudioExtractionCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqliteAudioExtractionCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<AudioExtractionRecord?> GetAsync(
        string runId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM audio_extractions WHERE run_id = $run_id;";
        command.Parameters.AddWithValue("$run_id", runId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<AudioExtractionRecord>(json) : null;
    }

    public async Task<AudioExtractionRecord?> GetLatestBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json
            FROM audio_extractions
            WHERE source_id = $source_id
            ORDER BY completed_at DESC, run_id DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<AudioExtractionRecord>(json) : null;
    }

    public async Task UpsertAsync(
        AudioExtractionRecord extraction,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(extraction);
        ArgumentException.ThrowIfNullOrWhiteSpace(extraction.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(extraction.SourceId);
        ArgumentNullException.ThrowIfNull(extraction.Artifact);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO audio_extractions(run_id, source_id, completed_at, payload_json)
            VALUES ($run_id, $source_id, $completed_at, $payload_json)
            ON CONFLICT(run_id) DO UPDATE SET
                source_id = excluded.source_id,
                completed_at = excluded.completed_at,
                payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$run_id", extraction.RunId);
        command.Parameters.AddWithValue("$source_id", extraction.SourceId);
        command.Parameters.AddWithValue("$completed_at", extraction.CompletedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(extraction));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
