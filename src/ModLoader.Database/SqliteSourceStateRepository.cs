using System.Globalization;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;

namespace ModLoader.Database;

/// <summary>SQLite storage of the last known state of each source.</summary>
public sealed class SqliteSourceStateRepository : ISourceStateRepository
{
    private readonly ModLoaderDatabase _db;

    public SqliteSourceStateRepository(ModLoaderDatabase db) => _db = db;

    public async Task<SourceState?> GetAsync(string sourceId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_id, health, message, last_checked_at, item_count, loaded_pages, has_more FROM source_state WHERE source_id = $id LIMIT 1;";
        command.Parameters.AddWithValue("$id", sourceId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async Task<IReadOnlyList<SourceState>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_id, health, message, last_checked_at, item_count, loaded_pages, has_more FROM source_state;";

        var list = new List<SourceState>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(Read(reader));
        }

        return list;
    }

    public async Task SaveAsync(SourceState state, CancellationToken cancellationToken = default)
    {
        await _db.WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO source_state (source_id, health, message, last_checked_at, item_count, loaded_pages, has_more)
                VALUES ($id, $health, $message, $checked, $count, $pages, $more)
                ON CONFLICT(source_id) DO UPDATE SET
                    health = excluded.health,
                    message = excluded.message,
                    last_checked_at = excluded.last_checked_at,
                    item_count = excluded.item_count,
                    loaded_pages = excluded.loaded_pages,
                    has_more = excluded.has_more;
                """;
            command.Parameters.AddWithValue("$id", state.SourceId);
            command.Parameters.AddWithValue("$health", (int)state.Health);
            command.Parameters.AddWithValue("$message", (object?)state.Message ?? DBNull.Value);
            command.Parameters.AddWithValue("$checked", state.LastCheckedAt.HasValue
                ? state.LastCheckedAt.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
                : DBNull.Value);
            command.Parameters.AddWithValue("$count", state.ItemCount);
            command.Parameters.AddWithValue("$pages", state.LoadedPages);
            command.Parameters.AddWithValue("$more", state.HasMorePages ? 1 : 0);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _db.WriteLock.Release();
        }
    }

    private static SourceState Read(Microsoft.Data.Sqlite.SqliteDataReader reader) =>
        new()
        {
            SourceId = reader.GetString(0),
            Health = (SourceHealth)reader.GetInt32(1),
            Message = reader.IsDBNull(2) ? null : reader.GetString(2),
            LastCheckedAt = reader.IsDBNull(3)
                ? null
                : DateTimeOffset.TryParse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                    ? parsed
                    : null,
            ItemCount = reader.GetInt32(4),
            LoadedPages = reader.GetInt32(5),
            HasMorePages = reader.GetInt32(6) != 0
        };
}
