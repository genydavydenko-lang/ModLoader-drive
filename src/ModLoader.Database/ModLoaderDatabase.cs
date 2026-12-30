using Microsoft.Data.Sqlite;

namespace ModLoader.Database;

/// <summary>
/// Owns the SQLite database file: connection creation, schema creation and a write lock
/// that serializes writes from parallel source refreshes.
/// </summary>
public sealed class ModLoaderDatabase
{
    public const int SchemaVersion = 1;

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
            PRIMARY KEY (source_id, external_id)
        );

        CREATE INDEX IF NOT EXISTS ix_mods_title ON mods(title);
        CREATE INDEX IF NOT EXISTS ix_mods_fetched_at ON mods(fetched_at);

        CREATE TABLE IF NOT EXISTS source_state (
            source_id TEXT PRIMARY KEY,
            health INTEGER NOT NULL,
            message TEXT NULL,
            last_checked_at TEXT NULL,
            item_count INTEGER NOT NULL DEFAULT 0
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

    /// <summary>Creates the database file and the schema when they do not exist.</summary>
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

            await using (var check = connection.CreateCommand())
            {
                check.CommandText = "SELECT COUNT(*) FROM schema_info;";
                var count = Convert.ToInt64(await check.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                if (count == 0)
                {
                    await using var insert = connection.CreateCommand();
                    insert.CommandText = "INSERT INTO schema_info(version) VALUES ($v);";
                    insert.Parameters.AddWithValue("$v", SchemaVersion);
                    await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            WriteLock.Release();
        }
    }
}
