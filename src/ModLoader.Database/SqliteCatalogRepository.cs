using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;

namespace ModLoader.Database;

/// <summary>SQLite implementation of the catalog cache.</summary>
public sealed class SqliteCatalogRepository : ICatalogRepository
{
    private readonly ModLoaderDatabase _db;

    public SqliteCatalogRepository(ModLoaderDatabase db) => _db = db;

    private const string SelectColumns =
        "source_id, external_id, title, url, image_url, description, author, download_url, downloads, category, published_at, fetched_at, tags_json, gallery_json";

    private const string InsertHeader =
        "INSERT INTO mods (source_id, external_id, title, url, image_url, description, author, download_url, downloads, category, published_at, fetched_at, tags_json, gallery_json)";

    private const string UpsertTail = """
        ON CONFLICT(source_id, external_id) DO UPDATE SET
            title = excluded.title,
            url = excluded.url,
            image_url = excluded.image_url,
            description = excluded.description,
            author = excluded.author,
            download_url = excluded.download_url,
            downloads = excluded.downloads,
            category = excluded.category,
            published_at = excluded.published_at,
            fetched_at = excluded.fetched_at,
            tags_json = excluded.tags_json,
            gallery_json = excluded.gallery_json;
        """;

    public async Task ReplaceSourceItemsAsync(string sourceId, IReadOnlyCollection<ModItem> items, CancellationToken cancellationToken = default)
    {
        await _db.WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

            await using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = "DELETE FROM mods WHERE source_id = $source;";
                delete.Parameters.AddWithValue("$source", sourceId);
                await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await InsertItemsAsync(connection, transaction, items, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _db.WriteLock.Release();
        }
    }

    public async Task<int> UpsertManyAsync(IReadOnlyCollection<ModItem> items, CancellationToken cancellationToken = default)
    {
        if (items.Count == 0)
        {
            return 0;
        }

        await _db.WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var affected = await InsertItemsAsync(connection, transaction, items, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return affected;
        }
        finally
        {
            _db.WriteLock.Release();
        }
    }

    public async Task<int> UpsertAsync(ModItem item, CancellationToken cancellationToken = default)
    {
        await _db.WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = $"{InsertHeader} VALUES ($source, $external, $title, $url, $image, $description, $author, $download, $downloads, $category, $published, $fetched, $tags, $gallery) {UpsertTail}";
            AddItemParameters(command);
            SetItemParameters(command, item);
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _db.WriteLock.Release();
        }
    }

    private static async Task<int> InsertItemsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyCollection<ModItem> items,
        CancellationToken cancellationToken)
    {
        await using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"{InsertHeader} VALUES ($source, $external, $title, $url, $image, $description, $author, $download, $downloads, $category, $published, $fetched, $tags, $gallery) {UpsertTail}";
        AddItemParameters(insert);

        var affected = 0;
        foreach (var item in items)
        {
            SetItemParameters(insert, item);
            affected += await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return affected;
    }

    public async Task<ModItem?> FindAsync(string sourceId, string externalId, CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SelectColumns} FROM mods WHERE source_id = $source AND external_id = $external LIMIT 1;";
        command.Parameters.AddWithValue("$source", sourceId);
        command.Parameters.AddWithValue("$external", externalId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? ReadItem(reader) : null;
    }

    public async Task<IReadOnlyList<ModItem>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SelectColumns} FROM mods;";

        var items = new List<ModItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(ReadItem(reader));
        }

        return items;
    }

    public async Task<IReadOnlyList<ModItem>> GetRecentAsync(int count, CancellationToken cancellationToken = default)
    {
        if (count <= 0)
        {
            return Array.Empty<ModItem>();
        }

        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SelectColumns} FROM mods ORDER BY fetched_at DESC, title ASC LIMIT $count;";
        command.Parameters.AddWithValue("$count", count);

        var items = new List<ModItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            items.Add(ReadItem(reader));
        }

        return items;
    }

    public async Task<IReadOnlyDictionary<string, int>> CountBySourceAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT source_id, COUNT(*) FROM mods GROUP BY source_id;";

        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result[reader.GetString(0)] = reader.GetInt32(1);
        }

        return result;
    }

    private static void AddItemParameters(SqliteCommand command)
    {
        command.Parameters.Add("$source", SqliteType.Text);
        command.Parameters.Add("$external", SqliteType.Text);
        command.Parameters.Add("$title", SqliteType.Text);
        command.Parameters.Add("$url", SqliteType.Text);
        command.Parameters.Add("$image", SqliteType.Text);
        command.Parameters.Add("$description", SqliteType.Text);
        command.Parameters.Add("$author", SqliteType.Text);
        command.Parameters.Add("$download", SqliteType.Text);
        command.Parameters.Add("$downloads", SqliteType.Integer);
        command.Parameters.Add("$category", SqliteType.Text);
        command.Parameters.Add("$published", SqliteType.Text);
        command.Parameters.Add("$fetched", SqliteType.Text);
        command.Parameters.Add("$tags", SqliteType.Text);
        command.Parameters.Add("$gallery", SqliteType.Text);
    }

    private static void SetItemParameters(SqliteCommand command, ModItem item)
    {
        command.Parameters["$source"].Value = item.SourceId;
        command.Parameters["$external"].Value = item.ExternalId;
        command.Parameters["$title"].Value = item.Title;
        command.Parameters["$url"].Value = (object?)item.Url ?? DBNull.Value;
        command.Parameters["$image"].Value = (object?)item.ImageUrl ?? DBNull.Value;
        command.Parameters["$description"].Value = (object?)item.Description ?? DBNull.Value;
        command.Parameters["$author"].Value = (object?)item.Author ?? DBNull.Value;
        command.Parameters["$download"].Value = (object?)item.DownloadUrl ?? DBNull.Value;
        command.Parameters["$downloads"].Value = item.Downloads.HasValue ? item.Downloads.Value : DBNull.Value;
        command.Parameters["$category"].Value = (object?)item.Category ?? DBNull.Value;
        command.Parameters["$published"].Value = item.PublishedAt.HasValue ? FormatDate(item.PublishedAt.Value) : DBNull.Value;
        command.Parameters["$fetched"].Value = FormatDate(item.FetchedAt);
        command.Parameters["$tags"].Value = item.Tags is { Count: > 0 } ? JsonSerializer.Serialize(item.Tags) : DBNull.Value;
        command.Parameters["$gallery"].Value = item.GalleryUrls is { Count: > 0 } ? JsonSerializer.Serialize(item.GalleryUrls) : DBNull.Value;
    }

    private static string FormatDate(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseDate(object value) =>
        value is string s && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
            ? parsed
            : null;

    private static IReadOnlyList<string>? ParseStringList(object value)
    {
        if (value is not string s || string.IsNullOrWhiteSpace(s))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<List<string>>(s);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ModItem ReadItem(SqliteDataReader reader) =>
        new()
        {
            SourceId = reader.GetString(0),
            ExternalId = reader.GetString(1),
            Title = reader.GetString(2),
            Url = reader.IsDBNull(3) ? null : reader.GetString(3),
            ImageUrl = reader.IsDBNull(4) ? null : reader.GetString(4),
            Description = reader.IsDBNull(5) ? null : reader.GetString(5),
            Author = reader.IsDBNull(6) ? null : reader.GetString(6),
            DownloadUrl = reader.IsDBNull(7) ? null : reader.GetString(7),
            Downloads = reader.IsDBNull(8) ? null : reader.GetInt64(8),
            Category = reader.IsDBNull(9) ? null : reader.GetString(9),
            PublishedAt = reader.IsDBNull(10) ? null : ParseDate(reader.GetValue(10)),
            FetchedAt = ParseDate(reader.GetValue(11)) ?? DateTimeOffset.UtcNow,
            Tags = reader.IsDBNull(12) ? null : ParseStringList(reader.GetValue(12)),
            GalleryUrls = reader.IsDBNull(13) ? null : ParseStringList(reader.GetValue(13))
        };
}
