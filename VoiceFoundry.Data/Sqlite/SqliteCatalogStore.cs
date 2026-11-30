using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace VoiceFoundry.Data.Sqlite;

internal sealed class SqliteCatalogStore
{
    private const int CurrentSchemaVersion = 3;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;

    public SqliteCatalogStore(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
            throw new ArgumentException("A SQLite database path is required.", nameof(databasePath));

        var fullPath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true,
        }.ToString();
    }

    public async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var versionCommand = connection.CreateCommand();
        versionCommand.CommandText = "PRAGMA user_version;";
        var storedVersion = Convert.ToInt32(
            await versionCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture);
        if (storedVersion > CurrentSchemaVersion)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw new InvalidDataException(
                $"The VoiceFoundry database schema is version {storedVersion}, but this application supports up to version {CurrentSchemaVersion}.");
        }
        if (storedVersion == CurrentSchemaVersion)
            return connection;

        await using var transaction = connection.BeginTransaction(deferred: false);
        await using var lockedVersionCommand = connection.CreateCommand();
        lockedVersionCommand.Transaction = transaction;
        lockedVersionCommand.CommandText = "PRAGMA user_version;";
        var migrationVersion = Convert.ToInt32(
            await lockedVersionCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            System.Globalization.CultureInfo.InvariantCulture);
        if (migrationVersion > CurrentSchemaVersion)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw new InvalidDataException(
                $"The VoiceFoundry database schema is version {migrationVersion}, but this application supports up to version {CurrentSchemaVersion}.");
        }
        if (migrationVersion == CurrentSchemaVersion)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }

        await using var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS sources (
                source_id TEXT NOT NULL PRIMARY KEY,
                payload_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS segments (
                source_id TEXT NOT NULL,
                segment_id TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                PRIMARY KEY (source_id, segment_id)
            );
            CREATE TABLE IF NOT EXISTS segment_decision_history (
                source_id TEXT NOT NULL,
                segment_id TEXT NOT NULL,
                superseded_by_run_id TEXT NOT NULL,
                input_audio_hash TEXT NULL,
                payload_json TEXT NOT NULL,
                FOREIGN KEY (source_id, segment_id) REFERENCES segments(source_id, segment_id) ON DELETE CASCADE
            );
            CREATE INDEX IF NOT EXISTS ix_segment_decision_history_segment ON segment_decision_history(source_id, segment_id);
            CREATE TABLE IF NOT EXISTS datasets (
                manifest_path TEXT NOT NULL PRIMARY KEY,
                payload_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS audio_extractions (
                run_id TEXT NOT NULL PRIMARY KEY,
                source_id TEXT NOT NULL,
                completed_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS vad_runs (
                run_id TEXT NOT NULL PRIMARY KEY,
                source_id TEXT NOT NULL,
                completed_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS audio_separations (
                run_id TEXT NOT NULL PRIMARY KEY,
                source_id TEXT NOT NULL,
                target TEXT NOT NULL,
                completed_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS diarization_runs (
                run_id TEXT NOT NULL PRIMARY KEY,
                source_id TEXT NOT NULL,
                completed_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS speaker_identification_runs (
                run_id TEXT NOT NULL PRIMARY KEY,
                source_id TEXT NOT NULL,
                completed_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS transcription_runs (
                run_id TEXT NOT NULL PRIMARY KEY,
                source_id TEXT NOT NULL,
                completed_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS alignment_runs (
                run_id TEXT NOT NULL PRIMARY KEY,
                source_id TEXT NOT NULL,
                input_run_id TEXT NOT NULL,
                completed_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS quality_runs (
                run_id TEXT NOT NULL PRIMARY KEY,
                source_id TEXT NOT NULL,
                input_run_id TEXT NOT NULL,
                completed_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS pipeline_jobs (
                job_id TEXT NOT NULL PRIMARY KEY,
                source_id TEXT NOT NULL,
                status TEXT NOT NULL,
                queued_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                payload_json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_segments_source_id ON segments(source_id);
            CREATE INDEX IF NOT EXISTS ix_audio_extractions_source_id ON audio_extractions(source_id);
            CREATE INDEX IF NOT EXISTS ix_vad_runs_source_id ON vad_runs(source_id);
            CREATE INDEX IF NOT EXISTS ix_audio_separations_source_target
                ON audio_separations(source_id, target);
            CREATE INDEX IF NOT EXISTS ix_diarization_runs_source_id ON diarization_runs(source_id);
            CREATE INDEX IF NOT EXISTS ix_speaker_identification_runs_source_id
                ON speaker_identification_runs(source_id);
            CREATE INDEX IF NOT EXISTS ix_transcription_runs_source_id
                ON transcription_runs(source_id);
            CREATE INDEX IF NOT EXISTS ix_alignment_runs_source_id
                ON alignment_runs(source_id);
            CREATE INDEX IF NOT EXISTS ix_quality_runs_source_id
                ON quality_runs(source_id);
            CREATE INDEX IF NOT EXISTS ix_pipeline_jobs_status_queued_at
                ON pipeline_jobs(status, queued_at);
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        if (migrationVersion < 2)
        {
            await using var migration = connection.CreateCommand();
            migration.Transaction = (SqliteTransaction)transaction;
            migration.CommandText = """
                ALTER TABLE segments ADD COLUMN pipeline_run_id TEXT NULL;
                UPDATE segments AS stored_segment
                SET pipeline_run_id = (
                    SELECT quality_run.run_id
                    FROM quality_runs AS quality_run
                    WHERE quality_run.source_id = stored_segment.source_id
                      AND EXISTS (
                          SELECT 1
                          FROM json_each(quality_run.payload_json, '$.segments') AS quality_segment
                          WHERE json_extract(quality_segment.value, '$.id') = stored_segment.segment_id
                      )
                    ORDER BY quality_run.completed_at DESC, quality_run.run_id DESC
                    LIMIT 1
                )
                WHERE pipeline_run_id IS NULL;
                UPDATE segments
                SET payload_json = json_set(payload_json, '$.pipelineRunId', pipeline_run_id)
                WHERE pipeline_run_id IS NOT NULL;
                CREATE INDEX IF NOT EXISTS ix_segments_pipeline_run_id ON segments(pipeline_run_id);
                """;
            await migration.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var updateVersion = connection.CreateCommand();
        updateVersion.Transaction = (SqliteTransaction)transaction;
        updateVersion.CommandText = $"PRAGMA user_version = {CurrentSchemaVersion};";
        await updateVersion.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    public static T Deserialize<T>(string json) =>
        JsonSerializer.Deserialize<T>(json, JsonOptions)
        ?? throw new InvalidOperationException($"Stored catalog payload cannot be read as {typeof(T).Name}.");
}
