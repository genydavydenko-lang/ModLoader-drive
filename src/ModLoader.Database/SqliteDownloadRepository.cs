using System.Globalization;
using ModLoader.Core.Abstractions;
using ModLoader.Core.Models;

namespace ModLoader.Database;

/// <summary>SQLite history of download button clicks.</summary>
public sealed class SqliteDownloadRepository : IDownloadRepository
{
    private readonly ModLoaderDatabase _db;

    public SqliteDownloadRepository(ModLoaderDatabase db) => _db = db;

    public async Task<DownloadRecord> AddAsync(string sourceId, string externalId, string title, string url, CancellationToken cancellationToken = default)
    {
        var createdAt = DateTimeOffset.UtcNow;

        await _db.WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO downloads (source_id, external_id, title, url, created_at)
                VALUES ($source, $external, $title, $url, $created);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$source", sourceId);
            command.Parameters.AddWithValue("$external", externalId);
            command.Parameters.AddWithValue("$title", title);
            command.Parameters.AddWithValue("$url", url);
            command.Parameters.AddWithValue("$created", createdAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
            var id = Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));

            return new DownloadRecord
            {
                Id = id,
                SourceId = sourceId,
                ExternalId = externalId,
                Title = title,
                Url = url,
                CreatedAt = createdAt
            };
        }
        finally
        {
            _db.WriteLock.Release();
        }
    }

    public async Task<IReadOnlyList<DownloadRecord>> GetRecentAsync(int limit, CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            return Array.Empty<DownloadRecord>();
        }

        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, source_id, external_id, title, url, created_at FROM downloads ORDER BY id DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", limit);

        var list = new List<DownloadRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new DownloadRecord
            {
                Id = reader.GetInt64(0),
                SourceId = reader.GetString(1),
                ExternalId = reader.GetString(2),
                Title = reader.GetString(3),
                Url = reader.GetString(4),
                CreatedAt = DateTimeOffset.TryParse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                    ? parsed
                    : DateTimeOffset.UtcNow
            });
        }

        return list;
    }

    public async Task ClearAsync(CancellationToken cancellationToken = default)
    {
        await _db.WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM downloads;";
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _db.WriteLock.Release();
        }
    }
}
