using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed quality-evaluation result catalog.</summary>
public sealed class SqliteQualityAssessmentCatalog : IQualityAssessmentCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqliteQualityAssessmentCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<QualityEvaluationRecord?> GetAsync(string runId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM quality_runs WHERE run_id = $run_id;";
        command.Parameters.AddWithValue("$run_id", runId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<QualityEvaluationRecord>(json) : null;
    }

    public async Task<QualityEvaluationRecord?> GetLatestBySourceAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json FROM quality_runs
            WHERE source_id = $source_id
            ORDER BY completed_at DESC, run_id DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<QualityEvaluationRecord>(json) : null;
    }

    public async Task UpsertAsync(QualityEvaluationRecord quality, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(quality);
        ArgumentException.ThrowIfNullOrWhiteSpace(quality.RunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(quality.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(quality.InputRunId);
        ArgumentException.ThrowIfNullOrWhiteSpace(quality.Backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(quality.InputAudioPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(quality.OutputPath);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO quality_runs(run_id, source_id, input_run_id, completed_at, payload_json)
            VALUES ($run_id, $source_id, $input_run_id, $completed_at, $payload_json)
            ON CONFLICT(run_id) DO UPDATE SET
                source_id = excluded.source_id,
                input_run_id = excluded.input_run_id,
                completed_at = excluded.completed_at,
                payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$run_id", quality.RunId);
        command.Parameters.AddWithValue("$source_id", quality.SourceId);
        command.Parameters.AddWithValue("$input_run_id", quality.InputRunId);
        command.Parameters.AddWithValue("$completed_at", quality.CompletedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(quality));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
