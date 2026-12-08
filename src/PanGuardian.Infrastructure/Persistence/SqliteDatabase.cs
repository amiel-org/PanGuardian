using Microsoft.Data.Sqlite;

namespace PanGuardian.Infrastructure.Persistence;

public sealed class SqliteDatabase
{
    private readonly string _connectionString;

    public SqliteDatabase(string? databasePath = null)
    {
        var path = string.IsNullOrWhiteSpace(databasePath)
            ? AppDataPaths.GetDatabasePath()
            : databasePath;
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();

        EnsureSchema();
    }

    public SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void EnsureSchema()
    {
        using var conn = OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            PRAGMA journal_mode = WAL;

            CREATE TABLE IF NOT EXISTS scan_snapshot (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                scan_mode TEXT NOT NULL,
                drive_name TEXT NOT NULL,
                total_bytes INTEGER NOT NULL,
                used_bytes INTEGER NOT NULL,
                free_bytes INTEGER NOT NULL,
                created_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS snapshot_source (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                snapshot_id INTEGER NOT NULL,
                name TEXT NOT NULL,
                badge TEXT NOT NULL,
                size_bytes INTEGER NOT NULL,
                primary_path TEXT,
                FOREIGN KEY (snapshot_id) REFERENCES scan_snapshot(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS snapshot_directory (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                snapshot_id INTEGER NOT NULL,
                full_path TEXT NOT NULL,
                name TEXT NOT NULL,
                category TEXT NOT NULL,
                size_bytes INTEGER NOT NULL,
                file_count INTEGER NOT NULL,
                FOREIGN KEY (snapshot_id) REFERENCES scan_snapshot(id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS idx_snapshot_dir_snap ON snapshot_directory(snapshot_id);
            CREATE INDEX IF NOT EXISTS idx_snapshot_src_snap ON snapshot_source(snapshot_id);

            CREATE TABLE IF NOT EXISTS cleanup_audit (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                action_name TEXT NOT NULL,
                target_path TEXT NOT NULL,
                before_bytes INTEGER NOT NULL,
                after_bytes INTEGER NOT NULL,
                released_bytes INTEGER NOT NULL,
                success INTEGER NOT NULL,
                message TEXT NOT NULL,
                created_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS migration_state (
                source_path TEXT PRIMARY KEY,
                app_name TEXT NOT NULL,
                display_name TEXT NOT NULL,
                target_path TEXT NOT NULL,
                backup_path TEXT NOT NULL,
                state TEXT NOT NULL,
                success INTEGER NOT NULL,
                source_file_count INTEGER NOT NULL,
                target_file_count INTEGER NOT NULL,
                source_bytes INTEGER NOT NULL,
                target_bytes INTEGER NOT NULL,
                message TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL
            );
        ";
        cmd.ExecuteNonQuery();
    }
}
