using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed speaker-identification result catalog.</summary>
public sealed class SqliteSpeakerMatchCatalog : ISpeakerMatchCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqliteSpeakerMatchCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<SpeakerIdentificationRecord?> GetAsync(
        string runId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM speaker_identification_runs WHERE run_id = $run_id;";
        command.Parameters.AddWithValue("$run_id", runId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<SpeakerIdentificationRecord>(json) : null;
    }

    public async Task<SpeakerIdentificationRecord?> GetLatestBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json
            FROM speaker_identification_runs
            WHERE source_id = $source_id
            ORDER BY completed_at DESC, run_id DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<SpeakerIdentificationRecord>(json) : null;
    }

    public async Task UpsertAsync(
        SpeakerIdentificationRecord identification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identification);
        ArgumentException.ThrowIfNullOrWhiteSpace(identification.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(identification.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(identification.Backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(identification.Model);
        ArgumentException.ThrowIfNullOrWhiteSpace(identification.InputAudioPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(identification.TargetSpeaker);
        ArgumentException.ThrowIfNullOrWhiteSpace(identification.OutputPath);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO speaker_identification_runs(run_id, source_id, completed_at, payload_json)
            VALUES ($run_id, $source_id, $completed_at, $payload_json)
            ON CONFLICT(run_id) DO UPDATE SET
                source_id = excluded.source_id,
                completed_at = excluded.completed_at,
                payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$run_id", identification.RunId);
        command.Parameters.AddWithValue("$source_id", identification.SourceId);
        command.Parameters.AddWithValue("$completed_at", identification.CompletedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(identification));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
