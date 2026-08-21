using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed source-separation result catalog.</summary>
public sealed class SqliteAudioSeparationCatalog : IAudioSeparationCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqliteAudioSeparationCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<AudioSeparationRecord?> GetAsync(
        string runId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM audio_separations WHERE run_id = $run_id;";
        command.Parameters.AddWithValue("$run_id", runId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<AudioSeparationRecord>(json) : null;
    }

    public async Task<AudioSeparationRecord?> GetLatestBySourceAsync(
        string sourceId,
        string target,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json
            FROM audio_separations
            WHERE source_id = $source_id AND target = $target
            ORDER BY completed_at DESC, run_id DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);
        command.Parameters.AddWithValue("$target", target);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<AudioSeparationRecord>(json) : null;
    }

    public async Task UpsertAsync(
        AudioSeparationRecord separation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(separation);
        ArgumentException.ThrowIfNullOrWhiteSpace(separation.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(separation.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(separation.Backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(separation.Model);
        ArgumentException.ThrowIfNullOrWhiteSpace(separation.Target);
        ArgumentException.ThrowIfNullOrWhiteSpace(separation.InputAudioPath);
        ArgumentNullException.ThrowIfNull(separation.Output);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO audio_separations(
                run_id, source_id, target, completed_at, payload_json)
            VALUES ($run_id, $source_id, $target, $completed_at, $payload_json)
            ON CONFLICT(run_id) DO UPDATE SET
                source_id = excluded.source_id,
                target = excluded.target,
                completed_at = excluded.completed_at,
                payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$run_id", separation.RunId);
        command.Parameters.AddWithValue("$source_id", separation.SourceId);
        command.Parameters.AddWithValue("$target", separation.Target);
        command.Parameters.AddWithValue("$completed_at", separation.CompletedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(separation));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
