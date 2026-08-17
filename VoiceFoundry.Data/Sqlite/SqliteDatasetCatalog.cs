using VoiceFoundry.Core.Abstractions;
using VoiceFoundry.Core.Models;

namespace VoiceFoundry.Data.Sqlite;

/// <summary>SQLite-backed exported-dataset catalog.</summary>
public sealed class SqliteDatasetCatalog : IDatasetCatalog
{
    private readonly SqliteCatalogStore _store;

    public SqliteDatasetCatalog(string databasePath)
    {
        _store = new SqliteCatalogStore(databasePath);
    }

    public async Task<ExportedDataset?> GetAsync(
        string manifestPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM datasets WHERE manifest_path = $manifest_path;";
        command.Parameters.AddWithValue("$manifest_path", manifestPath);

        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is string json ? SqliteCatalogStore.Deserialize<ExportedDataset>(json) : null;
    }

    public async Task<IReadOnlyList<ExportedDataset>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload_json FROM datasets ORDER BY manifest_path;";

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var datasets = new List<ExportedDataset>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            datasets.Add(SqliteCatalogStore.Deserialize<ExportedDataset>(reader.GetString(0)));
        return datasets;
    }

    public async Task UpsertAsync(
        ExportedDataset dataset,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataset.ManifestPath);

        await using var connection = await _store.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO datasets(manifest_path, payload_json)
            VALUES ($manifest_path, $payload_json)
            ON CONFLICT(manifest_path) DO UPDATE SET payload_json = excluded.payload_json;
            """;
        command.Parameters.AddWithValue("$manifest_path", dataset.ManifestPath);
        command.Parameters.AddWithValue("$payload_json", SqliteCatalogStore.Serialize(dataset));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
