using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Infrastructure.Persistence;

public sealed class SqliteMigrationStateRepository : IMigrationStateRepository
{
    private readonly SqliteDatabase _db;

    public SqliteMigrationStateRepository(SqliteDatabase db)
    {
        _db = db;
    }

    public void UpsertState(MigrationStateRecordDto record)
    {
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO migration_state (
                source_path, app_name, display_name, target_path, backup_path,
                state, success, source_file_count, target_file_count,
                source_bytes, target_bytes, message, updated_at_utc
            ) VALUES (
                $source, $app, $display, $target, $backup,
                $state, $success, $srcFiles, $dstFiles,
                $srcBytes, $dstBytes, $msg, $updated
            )
            ON CONFLICT(source_path) DO UPDATE SET
                app_name = excluded.app_name,
                display_name = excluded.display_name,
                target_path = excluded.target_path,
                backup_path = excluded.backup_path,
                state = excluded.state,
                success = excluded.success,
                source_file_count = excluded.source_file_count,
                target_file_count = excluded.target_file_count,
                source_bytes = excluded.source_bytes,
                target_bytes = excluded.target_bytes,
                message = excluded.message,
                updated_at_utc = excluded.updated_at_utc;
        ";

        cmd.Parameters.AddWithValue("$source", record.SourcePath);
        cmd.Parameters.AddWithValue("$app", record.AppName);
        cmd.Parameters.AddWithValue("$display", record.DisplayName);
        cmd.Parameters.AddWithValue("$target", record.TargetPath);
        cmd.Parameters.AddWithValue("$backup", record.BackupPath);
        cmd.Parameters.AddWithValue("$state", record.State);
        cmd.Parameters.AddWithValue("$success", record.Success ? 1 : 0);
        cmd.Parameters.AddWithValue("$srcFiles", record.SourceFileCount);
        cmd.Parameters.AddWithValue("$dstFiles", record.TargetFileCount);
        cmd.Parameters.AddWithValue("$srcBytes", record.SourceBytes);
        cmd.Parameters.AddWithValue("$dstBytes", record.TargetBytes);
        cmd.Parameters.AddWithValue("$msg", record.Message);
        cmd.Parameters.AddWithValue("$updated", record.UpdatedAtUtc.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyDictionary<string, MigrationStateRecordDto> GetAllLatestStates()
    {
        var result = new Dictionary<string, MigrationStateRecordDto>(StringComparer.OrdinalIgnoreCase);
        using var conn = _db.OpenConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT source_path, app_name, display_name, target_path, backup_path,
                   state, success, source_file_count, target_file_count,
                   source_bytes, target_bytes, message, updated_at_utc
            FROM migration_state;
        ";

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var rec = new MigrationStateRecordDto
            {
                SourcePath = reader.GetString(0),
                AppName = reader.GetString(1),
                DisplayName = reader.GetString(2),
                TargetPath = reader.GetString(3),
                BackupPath = reader.GetString(4),
                State = reader.GetString(5),
                Success = reader.GetInt64(6) == 1,
                SourceFileCount = reader.GetInt64(7),
                TargetFileCount = reader.GetInt64(8),
                SourceBytes = reader.GetInt64(9),
                TargetBytes = reader.GetInt64(10),
                Message = reader.GetString(11),
                UpdatedAtUtc = DateTime.TryParse(reader.GetString(12), out var dt) ? dt.ToUniversalTime() : DateTime.UtcNow
            };
            result[rec.SourcePath] = rec;
        }

        return result;
    }
}
