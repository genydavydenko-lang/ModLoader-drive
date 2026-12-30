using Microsoft.Data.Sqlite;

namespace ModLoader.Database;

/// <summary>
/// Owns the SQLite database file: connection creation, schema creation/migration and a write lock
/// that serializes writes from parallel source refreshes and downloads.
/// </summary>
public sealed class ModLoaderDatabase
{
    public const int SchemaVersion = 2;

    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS schema_info (
            version INTEGER NOT NULL
        );

        CREATE TABLE IF NOT EXISTS settings (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL,
            updated_at TEXT NOT NULL
        );

        CREATE TABLE IF NOT EXISTS mods (
            source_id TEXT NOT NULL,
            external_id TEXT NOT NULL,
            title TEXT NOT NULL,
            url TEXT NULL,
            image_url TEXT NULL,
            description TEXT NULL,
            author TEXT NULL,
            download_url TEXT NULL,
            downloads INTEGER NULL,
            category TEXT NULL,
            published_at TEXT NULL,
            fetched_at TEXT NOT NULL,
            tags_json TEXT NULL,
            gallery_json TEXT NULL,
            PRIMARY KEY (source_id, external_id)
        );

        CREATE INDEX IF NOT EXISTS ix_mods_title ON mods(title);
        CREATE INDEX IF NOT EXISTS ix_mods_fetched_at ON mods(fetched_at);

        CREATE TABLE IF NOT EXISTS source_state (
            source_id TEXT PRIMARY KEY,
            health INTEGER NOT NULL,
            message TEXT NULL,
            last_checked_at TEXT NULL,
            item_count INTEGER NOT NULL DEFAULT 0,
            loaded_pages INTEGER NOT NULL DEFAULT 0,
            has_more INTEGER NOT NULL DEFAULT 0
        );

        CREATE TABLE IF NOT EXISTS downloads (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            source_id TEXT NOT NULL,
            external_id TEXT NOT NULL,
            title TEXT NOT NULL,
            url TEXT NOT NULL,
            created_at TEXT NOT NULL
        );

        CREATE INDEX IF NOT EXISTS ix_downloads_created_at ON downloads(created_at);
        """;

    public ModLoaderDatabase(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("Путь к базе данных не задан.", nameof(databasePath));
        }

        DatabasePath = Path.GetFullPath(databasePath);
        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            DefaultTimeout = 30
        }.ToString();
    }

    public string DatabasePath { get; }

    public string ConnectionString { get; }

    /// <summary>Serializes writes on this database instance.</summary>
    public SemaphoreSlim WriteLock { get; } = new(1, 1);

    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Creates the database file and the schema, and upgrades V0.0.1 tables in place.</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await WriteLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            await using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
                await pragma.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var command = connection.CreateCommand())
            {
                command.CommandText = SchemaSql;
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            // V0.0.1 databases get the new columns through a lightweight migration.
            await EnsureColumnAsync(connection, "mods", "tags_json", "TEXT NULL", cancellationToken).ConfigureAwait(false);
            await EnsureColumnAsync(connection, "mods", "gallery_json", "TEXT NULL", cancellationToken).ConfigureAwait(false);
            await EnsureColumnAsync(connection, "source_state", "loaded_pages", "INTEGER NOT NULL DEFAULT 0", cancellationToken).ConfigureAwait(false);
            await EnsureColumnAsync(connection, "source_state", "has_more", "INTEGER NOT NULL DEFAULT 0", cancellationToken).ConfigureAwait(false);

            await using (var check = connection.CreateCommand())
            {
                check.CommandText = "SELECT COUNT(*), MAX(version) FROM schema_info;";
                await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                var count = reader.GetInt64(0);
                var version = reader.IsDBNull(1) ? 0 : reader.GetInt64(1);
                await reader.CloseAsync().ConfigureAwait(false);

                await using var update = connection.CreateCommand();
                if (count == 0)
                {
                    update.CommandText = "INSERT INTO schema_info(version) VALUES ($v);";
                }
                else if (version < SchemaVersion)
                {
                    update.CommandText = "UPDATE schema_info SET version = $v;";
                }
                else
                {
                    update.CommandText = string.Empty;
                }

                if (update.CommandText.Length > 0)
                {
                    update.Parameters.AddWithValue("$v", SchemaVersion);
                    await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            WriteLock.Release();
        }
    }

    private static async Task EnsureColumnAsync(
        SqliteConnection connection,
        string table,
        string column,
        string definition,
        CancellationToken cancellationToken)
    {
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = $"PRAGMA table_info({table});";
            await using var reader = await info.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
            }
        }

        await using var alter = connection.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        await alter.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
