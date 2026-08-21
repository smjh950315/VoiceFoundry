using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed diarization result catalog.</summary>
public sealed class SqliteSpeakerTurnCatalog : ISpeakerTurnCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqliteSpeakerTurnCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<SpeakerDiarizationRecord?> GetAsync(
        string runId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM diarization_runs WHERE run_id = $run_id;";
        command.Parameters.AddWithValue("$run_id", runId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<SpeakerDiarizationRecord>(json) : null;
    }

    public async Task<SpeakerDiarizationRecord?> GetLatestBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json
            FROM diarization_runs
            WHERE source_id = $source_id
            ORDER BY completed_at DESC, run_id DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<SpeakerDiarizationRecord>(json) : null;
    }

    public async Task UpsertAsync(
        SpeakerDiarizationRecord diarization,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(diarization);
        ArgumentException.ThrowIfNullOrWhiteSpace(diarization.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(diarization.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(diarization.Backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(diarization.Model);
        ArgumentException.ThrowIfNullOrWhiteSpace(diarization.InputAudioPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(diarization.OutputPath);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO diarization_runs(run_id, source_id, completed_at, payload_json)
            VALUES ($run_id, $source_id, $completed_at, $payload_json)
            ON CONFLICT(run_id) DO UPDATE SET
                source_id = excluded.source_id,
                completed_at = excluded.completed_at,
                payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$run_id", diarization.RunId);
        command.Parameters.AddWithValue("$source_id", diarization.SourceId);
        command.Parameters.AddWithValue("$completed_at", diarization.CompletedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(diarization));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
