using Microsoft.Data.Sqlite;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Infrastructure.Persistence;

public sealed class SqliteSnapshotRepository : ISnapshotRepository
{
    private readonly SqliteDatabase _db;

    public SqliteSnapshotRepository(SqliteDatabase db)
    {
        _db = db;
    }

    public long SaveSnapshot(DashboardSnapshotDto snapshot)
    {
        using var conn = _db.OpenConnection();
        using var tx = conn.BeginTransaction();

        long snapshotId;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO scan_snapshot (scan_mode, drive_name, total_bytes, used_bytes, free_bytes, created_at_utc)
                VALUES ($mode, $drive, $total, $used, $free, $created);
                SELECT last_insert_rowid();
            ";
            cmd.Parameters.AddWithValue("$mode", snapshot.ScanMode);
            cmd.Parameters.AddWithValue("$drive", snapshot.DriveName);
            cmd.Parameters.AddWithValue("$total", snapshot.TotalBytes);
            cmd.Parameters.AddWithValue("$used", snapshot.UsedBytes);
            cmd.Parameters.AddWithValue("$free", snapshot.FreeBytes);
            cmd.Parameters.AddWithValue("$created", snapshot.ScannedAtUtc.ToString("O"));
            snapshotId = Convert.ToInt64(cmd.ExecuteScalar());
        }

        foreach (var src in snapshot.TopSources)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO snapshot_source (snapshot_id, name, badge, size_bytes, primary_path)
                VALUES ($sid, $name, $badge, $size, $path);
            ";
            cmd.Parameters.AddWithValue("$sid", snapshotId);
            cmd.Parameters.AddWithValue("$name", src.Name);
            cmd.Parameters.AddWithValue("$badge", src.Badge);
            cmd.Parameters.AddWithValue("$size", src.SizeBytes);
            cmd.Parameters.AddWithValue("$path", (object?)src.PrimaryPath ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }

        foreach (var dir in snapshot.TopDirectories)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO snapshot_directory (snapshot_id, full_path, name, category, size_bytes, file_count)
                VALUES ($sid, $path, $name, $cat, $size, $count);
            ";
            cmd.Parameters.AddWithValue("$sid", snapshotId);
            cmd.Parameters.AddWithValue("$path", dir.FullPath);
            cmd.Parameters.AddWithValue("$name", dir.Name);
            cmd.Parameters.AddWithValue("$cat", dir.Category);
            cmd.Parameters.AddWithValue("$size", dir.SizeBytes);
            cmd.Parameters.AddWithValue("$count", dir.FileCount);
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
        return snapshotId;
    }

    public DashboardSnapshotDto? GetLatestSnapshot()
    {
        var recent = GetRecentSnapshots(1);
        if (recent.Count == 0)
        {
            return null;
        }

        var latest = recent[0];
        return new DashboardSnapshotDto
        {
            SnapshotId = latest.Id,
            ScanMode = latest.ScanMode,
            DriveName = latest.DriveName,
            TotalBytes = latest.TotalBytes,
            UsedBytes = latest.UsedBytes,
            FreeBytes = latest.FreeBytes,
            ScannedAtUtc = latest.CreatedAtUtc,
            RecentSnapshots = recent
        };
    }

    public IReadOnlyList<ScanSnapshotSummaryDto> GetRecentSnapshots(int limit = 15)
    {
        var list = new List<ScanSnapshotSummaryDto>();
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT id, scan_mode, drive_name, total_bytes, used_bytes, free_bytes, created_at_utc
            FROM scan_snapshot
            ORDER BY id DESC
            LIMIT $limit;
        ";
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 100));

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new ScanSnapshotSummaryDto
            {
                Id = reader.GetInt64(0),
                ScanMode = reader.GetString(1),
                DriveName = reader.GetString(2),
                TotalBytes = reader.GetInt64(3),
                UsedBytes = reader.GetInt64(4),
                FreeBytes = reader.GetInt64(5),
                CreatedAtUtc = DateTime.TryParse(reader.GetString(6), out var dt) ? dt.ToUniversalTime() : DateTime.UtcNow
            });
        }

        return list;
    }

    public IReadOnlyDictionary<string, long> GetPreviousDirectorySizes(long? excludeSnapshotId = null)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var prevId = GetLatestSnapshotId(excludeSnapshotId);
        if (prevId is null)
        {
            return map;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT full_path, size_bytes FROM snapshot_directory WHERE snapshot_id = $sid;";
        cmd.Parameters.AddWithValue("$sid", prevId.Value);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = reader.GetInt64(1);
        }

        return map;
    }

    public IReadOnlyDictionary<string, long> GetPreviousSourceSizes(long? excludeSnapshotId = null)
    {
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var prevId = GetLatestSnapshotId(excludeSnapshotId);
        if (prevId is null)
        {
            return map;
        }

        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, size_bytes FROM snapshot_source WHERE snapshot_id = $sid;";
        cmd.Parameters.AddWithValue("$sid", prevId.Value);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = reader.GetInt64(1);
        }

        return map;
    }

    public void RecordCleanupAudit(string actionName, string targetPath, long beforeBytes, long afterBytes, bool success, string message)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO cleanup_audit (action_name, target_path, before_bytes, after_bytes, released_bytes, success, message, created_at_utc)
            VALUES ($action, $path, $before, $after, $released, $ok, $msg, $created);
        ";
        cmd.Parameters.AddWithValue("$action", actionName);
        cmd.Parameters.AddWithValue("$path", targetPath);
        cmd.Parameters.AddWithValue("$before", beforeBytes);
        cmd.Parameters.AddWithValue("$after", afterBytes);
        cmd.Parameters.AddWithValue("$released", Math.Max(0, beforeBytes - afterBytes));
        cmd.Parameters.AddWithValue("$ok", success ? 1 : 0);
        cmd.Parameters.AddWithValue("$msg", message);
        cmd.Parameters.AddWithValue("$created", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    private long? GetLatestSnapshotId(long? excludeSnapshotId)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        if (excludeSnapshotId.HasValue)
        {
            cmd.CommandText = "SELECT id FROM scan_snapshot WHERE id <> $exclude ORDER BY id DESC LIMIT 1;";
            cmd.Parameters.AddWithValue("$exclude", excludeSnapshotId.Value);
        }
        else
        {
            cmd.CommandText = "SELECT id FROM scan_snapshot ORDER BY id DESC LIMIT 1;";
        }

        var result = cmd.ExecuteScalar();
        return result is null || result == DBNull.Value ? null : Convert.ToInt64(result);
    }
}
