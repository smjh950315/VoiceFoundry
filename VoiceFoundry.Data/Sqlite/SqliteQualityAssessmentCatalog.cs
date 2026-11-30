using Microsoft.Data.Sqlite;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed quality-evaluation result catalog.</summary>
public sealed class SqliteQualityAssessmentCatalog : IQualityAssessmentCatalog
{
    private static readonly ReviewDecision PendingReview = new();
    private static readonly AuthorizationDecision PendingAuthorization = new();
    private static readonly EnrollmentDecision NoEnrollment = new();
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
        await using var transaction = connection.BeginTransaction(deferred: false);
        var previousAudioHashes = new Dictionary<string, string?>(StringComparer.Ordinal);
        var segmentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var segment in quality.Segments)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentException.ThrowIfNullOrWhiteSpace(segment.Id);
            if (segment.SourceId != quality.SourceId || !segmentIds.Add(segment.Id))
                throw new ArgumentException("A quality run must contain unique segment IDs belonging to its source.", nameof(quality));

            var managed = await ApplyStoredDecisionsAsync(connection, transaction, segment, quality,
                previousAudioHashes, cancellationToken).ConfigureAwait(false);
            await SqliteSegmentCatalog.WriteAsync(connection, transaction, managed, cancellationToken).ConfigureAwait(false);
        }

        // Resolve all previous versions before replacing the run row, including on a same-ID retry.
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO quality_runs(run_id, source_id, input_run_id, completed_at, payload_json)
            VALUES ($run_id, $source_id, $input_run_id, $completed_at, $payload_json)
            ON CONFLICT(run_id) DO UPDATE SET
                source_id = excluded.source_id,
                input_run_id = excluded.input_run_id,
                completed_at = excluded.completed_at,
                payload_json = excluded.payload_json
            WHERE quality_runs.source_id = excluded.source_id AND NOT EXISTS (
                SELECT segment_id FROM segments WHERE pipeline_run_id = $run_id
                EXCEPT
                SELECT json_extract(value, '$.id') FROM json_each(excluded.payload_json, '$.segments')
            );
            """;
        command.Parameters.AddWithValue("$run_id", quality.RunId);
        command.Parameters.AddWithValue("$source_id", quality.SourceId);
        command.Parameters.AddWithValue("$input_run_id", quality.InputRunId);
        command.Parameters.AddWithValue("$completed_at", quality.CompletedAt.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(quality));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 0)
            throw new InvalidOperationException($"Quality run '{quality.RunId}' cannot change source or omit segments still attributed to it.");
        cancellationToken.ThrowIfCancellationRequested();
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<VoiceSegment> ApplyStoredDecisionsAsync(SqliteConnection connection, SqliteTransaction transaction,
        VoiceSegment segment, QualityEvaluationRecord quality, Dictionary<string, string?> previousAudioHashes, CancellationToken cancellationToken)
    {
        var managed = segment with
        {
            PipelineRunId = quality.RunId,
            Review = PendingReview,
            Authorization = PendingAuthorization,
            Enrollment = NoEnrollment,
        };
        var previous = await SqliteSegmentCatalog.ReadAsync(connection, transaction, segment.SourceId, segment.Id, cancellationToken).ConfigureAwait(false);
        if (previous is null || (previous.Review == PendingReview && previous.Authorization == PendingAuthorization && previous.Enrollment == NoEnrollment))
            return managed;

        var previousHash = await ReadAudioHashAsync(connection, transaction, previous.PipelineRunId, previousAudioHashes, cancellationToken).ConfigureAwait(false);
        if (!SameReviewedMaterial(previous, managed, previousHash, quality.Provenance?.InputContentHash))
        {
            await ArchiveDecisionsAsync(connection, transaction, previous, previousHash, quality.RunId, cancellationToken).ConfigureAwait(false);
            return managed;
        }
        return SegmentGateEvaluator.ClearEnrollmentWhenIneligible(managed with
        {
            Review = previous.Review,
            Authorization = previous.Authorization,
            Enrollment = previous.Enrollment,
        }, "quality");
    }

    private static bool SameReviewedMaterial(VoiceSegment previous, VoiceSegment current, string? previousHash, string? currentHash) =>
        !string.IsNullOrWhiteSpace(previousHash) && string.Equals(previousHash, currentHash, StringComparison.OrdinalIgnoreCase) &&
        previous.StartSeconds == current.StartSeconds && previous.EndSeconds == current.EndSeconds &&
        previous.Text == current.Text && previous.Speaker == current.Speaker && previous.TargetSpeaker == current.TargetSpeaker &&
        previous.Words.Select(ReviewedWord).SequenceEqual(current.Words.Select(ReviewedWord));

    private static (string Word, double Start, double End) ReviewedWord(WordTiming word) =>
        (word.Word, word.StartSeconds, word.EndSeconds);

    private static async Task<string?> ReadAudioHashAsync(SqliteConnection connection, SqliteTransaction transaction,
        string? runId, Dictionary<string, string?> hashes, CancellationToken cancellationToken)
    {
        if (runId is null)
            return null;
        if (hashes.TryGetValue(runId, out var hash))
            return hash;
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT json_extract(payload_json, '$.provenance.inputContentHash') FROM quality_runs WHERE run_id = $run_id;";
        command.Parameters.AddWithValue("$run_id", runId);
        hash = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
        hashes.Add(runId, hash);
        return hash;
    }

    private static async Task ArchiveDecisionsAsync(SqliteConnection connection, SqliteTransaction transaction,
        VoiceSegment previous, string? audioHash, string supersededByRunId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO segment_decision_history(source_id, segment_id, superseded_by_run_id, input_audio_hash, payload_json)
            VALUES ($source, $segment, $run, $hash, $payload);
            """;
        command.Parameters.AddWithValue("$source", previous.SourceId);
        command.Parameters.AddWithValue("$segment", previous.Id);
        command.Parameters.AddWithValue("$run", supersededByRunId);
        command.Parameters.AddWithValue("$hash", (object?)audioHash ?? DBNull.Value);
        command.Parameters.AddWithValue("$payload", SqliteCatalogStore.Serialize(previous));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
