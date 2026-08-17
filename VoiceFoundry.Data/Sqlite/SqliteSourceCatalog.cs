using Microsoft.Data.Sqlite;
using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed source catalog.</summary>
public sealed class SqliteSourceCatalog : ISourceCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqliteSourceCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<SourceMedia?> GetAsync(
        string sourceId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM sources WHERE source_id = $source_id;";
        command.Parameters.AddWithValue("$source_id", sourceId);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<SourceMedia>(json) : null;
    }

    public async Task<IReadOnlyList<SourceMedia>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM sources ORDER BY source_id;";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var sources = new List<SourceMedia>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            sources.Add(SqliteCatalogStore.Deserialize<SourceMedia>(reader.GetString(0)));
        return sources;
    }

    public async Task UpsertAsync(
        SourceMedia source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(source.Id);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO sources(source_id, payload_json)
            VALUES ($source_id, $payload_json)
            ON CONFLICT(source_id) DO UPDATE SET payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$source_id", source.Id);
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(source));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
