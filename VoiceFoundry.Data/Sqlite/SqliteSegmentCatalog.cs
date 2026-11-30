using Microsoft.Data.Sqlite;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed voice-segment catalog.</summary>
public sealed class SqliteSegmentCatalog : ISegmentCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqliteSegmentCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<VoiceSegment?> GetAsync(
        string sourceId,
        string segmentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(segmentId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await ReadAsync(connection, null, sourceId, segmentId, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<VoiceSegment?> ReadAsync(SqliteConnection connection, SqliteTransaction? transaction,
        string sourceId, string segmentId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT payload_json
            FROM segments
            WHERE source_id = $source_id AND segment_id = $segment_id;
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);
        command.Parameters.AddWithValue("$segment_id", segmentId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<VoiceSegment>(json) : null;
    }

    public async Task<IReadOnlyList<VoiceSegment>> ListBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json
            FROM segments
            WHERE source_id = $source_id
            ORDER BY segment_id;
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var segments = new List<VoiceSegment>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            segments.Add(SqliteCatalogStore.Deserialize<VoiceSegment>(reader.GetString(0)));
        return segments;
    }

    public async Task<SegmentPage> QueryAsync(
        SegmentQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Offset < 0)
            throw new ArgumentOutOfRangeException(nameof(query), "Segment query offset cannot be negative.");
        if (query.Limit is < 1 or > 200)
            throw new ArgumentOutOfRangeException(nameof(query), "Segment query limit must be between 1 and 200.");

        var filters = new List<string>();
        if (!string.IsNullOrWhiteSpace(query.SourceId))
            filters.Add("source_id = $source_id");
        if (!string.IsNullOrWhiteSpace(query.JobId))
        {
            filters.Add(query.ExactJobId
                ? "lower(COALESCE(pipeline_run_id, '')) = $job_id"
                : "lower(COALESCE(pipeline_run_id, '')) LIKE $job_id");
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
            filters.Add("lower(COALESCE(json_extract(payload_json, '$.text'), '')) LIKE $search");
        if (query.ReviewStatus is not null)
            filters.Add("COALESCE(CAST(json_extract(payload_json, '$.review.status') AS INTEGER), 0) = $review_status");
        if (query.AuthorizationStatus is not null)
            filters.Add("COALESCE(CAST(json_extract(payload_json, '$.authorization.status') AS INTEGER), 0) = $authorization_status");
        if (query.QualityAccepted is not null)
            filters.Add("CAST(json_extract(payload_json, '$.quality.accepted') AS INTEGER) = $quality_accepted");
        if (query.EnrollmentSelected is not null)
            filters.Add("COALESCE(CAST(json_extract(payload_json, '$.enrollment.selected') AS INTEGER), 0) = $enrollment_selected");

        var where = filters.Count == 0 ? string.Empty : $" WHERE {string.Join(" AND ", filters)}";
        var orderExpression = query.SortBy switch
        {
            SegmentSortField.SourceId => "source_id COLLATE NOCASE",
            SegmentSortField.StartSeconds => "CAST(json_extract(payload_json, '$.startSeconds') AS REAL)",
            SegmentSortField.Quality => "CAST(json_extract(payload_json, '$.quality.accepted') AS INTEGER)",
            SegmentSortField.Review => "COALESCE(CAST(json_extract(payload_json, '$.review.status') AS INTEGER), 0)",
            SegmentSortField.Authorization => "COALESCE(CAST(json_extract(payload_json, '$.authorization.status') AS INTEGER), 0)",
            _ => throw new ArgumentOutOfRangeException(nameof(query), query.SortBy, "Unsupported segment sort field."),
        };
        var direction = query.Descending ? "DESC" : "ASC";

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var countCommand = connection.CreateCommand();
        countCommand.CommandText = $"SELECT COUNT(*) FROM segments{where};";
        AddQueryParameters(countCommand, query);
        var totalCount = Convert.ToInt32(await countCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));

        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT payload_json
            FROM segments{where}
            ORDER BY {orderExpression} {direction}, source_id ASC, segment_id ASC
            LIMIT $limit OFFSET $offset;
            """;
        AddQueryParameters(command, query);
        command.Parameters.AddWithValue("$limit", query.Limit);
        command.Parameters.AddWithValue("$offset", query.Offset);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var segments = new List<VoiceSegment>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            segments.Add(SqliteCatalogStore.Deserialize<VoiceSegment>(reader.GetString(0)));

        return new SegmentPage
        {
            Items = segments,
            TotalCount = totalCount,
            Offset = query.Offset,
            Limit = query.Limit,
        };
    }

    public async Task UpsertAsync(
        VoiceSegment segment,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentException.ThrowIfNullOrWhiteSpace(segment.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(segment.Id);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await WriteAsync(connection, null, segment, cancellationToken).ConfigureAwait(false);
    }

    public async Task<VoiceSegment> UpdateAsync(string sourceId, string segmentId, Func<VoiceSegment, VoiceSegment> update,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(segmentId);
        ArgumentNullException.ThrowIfNull(update);
        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction(deferred: false);
        var current = await ReadAsync(connection, transaction, sourceId, segmentId, cancellationToken).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"Segment '{segmentId}' was not found for source '{sourceId}'.");
        var updated = update(current);
        if (updated.SourceId != sourceId || updated.Id != segmentId)
            throw new InvalidOperationException("A segment edit cannot change its identity.");
        await WriteAsync(connection, transaction, updated, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return updated;
    }

    internal static async Task WriteAsync(SqliteConnection connection, SqliteTransaction? transaction,
        VoiceSegment segment, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO segments(source_id, segment_id, payload_json, pipeline_run_id)
            VALUES ($source_id, $segment_id, $payload_json, $pipeline_run_id)
            ON CONFLICT(source_id, segment_id) DO UPDATE SET
                payload_json = excluded.payload_json,
                pipeline_run_id = excluded.pipeline_run_id;
            """;
        command.Parameters.AddWithValue("$source_id", segment.SourceId);
        command.Parameters.AddWithValue("$segment_id", segment.Id);
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(segment));
        command.Parameters.AddWithValue("$pipeline_run_id", (object?)segment.PipelineRunId ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> DeleteAsync(
        string sourceId,
        string segmentId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(segmentId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM segments
            WHERE source_id = $source_id AND segment_id = $segment_id;
            """;
        command.Parameters.AddWithValue("$source_id", sourceId);
        command.Parameters.AddWithValue("$segment_id", segmentId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    public async Task<int> DeleteBySourceAsync(
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM segments WHERE source_id = $source_id;";
        command.Parameters.AddWithValue("$source_id", sourceId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void AddQueryParameters(Microsoft.Data.Sqlite.SqliteCommand command, SegmentQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.SourceId))
            command.Parameters.AddWithValue("$source_id", query.SourceId);
        if (!string.IsNullOrWhiteSpace(query.JobId))
        {
            var jobId = query.JobId.Trim().ToLowerInvariant();
            command.Parameters.AddWithValue("$job_id", query.ExactJobId ? jobId : $"%{jobId}%");
        }
        if (!string.IsNullOrWhiteSpace(query.Search))
            command.Parameters.AddWithValue("$search", $"%{query.Search.Trim().ToLowerInvariant()}%");
        if (query.ReviewStatus is { } reviewStatus)
            command.Parameters.AddWithValue("$review_status", (int)reviewStatus);
        if (query.AuthorizationStatus is { } authorizationStatus)
            command.Parameters.AddWithValue("$authorization_status", (int)authorizationStatus);
        if (query.QualityAccepted is { } qualityAccepted)
            command.Parameters.AddWithValue("$quality_accepted", qualityAccepted ? 1 : 0);
        if (query.EnrollmentSelected is { } enrollmentSelected)
            command.Parameters.AddWithValue("$enrollment_selected", enrollmentSelected ? 1 : 0);
    }
}
