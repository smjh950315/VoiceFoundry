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
        await using var command = connection.CreateCommand();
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

    public async Task UpsertAsync(
        VoiceSegment segment,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentException.ThrowIfNullOrWhiteSpace(segment.SourceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(segment.Id);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO segments(source_id, segment_id, payload_json)
            VALUES ($source_id, $segment_id, $payload_json)
            ON CONFLICT(source_id, segment_id) DO UPDATE SET payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$source_id", segment.SourceId);
        command.Parameters.AddWithValue("$segment_id", segment.Id);
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(segment));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
