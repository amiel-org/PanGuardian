using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Services;

public sealed class MigrationSwitchService : IMigrationSwitcher
{
    private readonly ISystemPlatformService _platformService;
    private readonly IMigrationStateRepository _stateRepo;

    public MigrationSwitchService(ISystemPlatformService platformService, IMigrationStateRepository stateRepo)
    {
        _platformService = platformService;
        _stateRepo = stateRepo;
    }

    public MigrationSwitchResultDto SwitchToJunction(MigrationCandidateDto candidate)
    {
        var sourcePath = candidate.SourcePath;
        var targetPath = candidate.SuggestedTargetPath;
        var backupPath = sourcePath + ".pangd.backup";

        try
        {
            if (candidate.IsProtected)
            {
                return BuildResult(sourcePath, targetPath, backupPath, false, "受保护目录禁止切换联接。");
            }

            if (!_platformService.IsApplicationClosed(candidate.AppName))
            {
                return BuildResult(sourcePath, targetPath, backupPath, false, $"检测到{candidate.AppName}仍在运行，已拒绝切换联接，请先完全退出应用。");
            }

            sourcePath = Path.GetFullPath(candidate.SourcePath);
            targetPath = Path.GetFullPath(candidate.SuggestedTargetPath);
            backupPath = sourcePath + ".pangd.backup";

            if (MigrationPrecheckService.PathsEqual(sourcePath, targetPath) ||
                MigrationPrecheckService.IsNestedPath(sourcePath, targetPath) ||
                MigrationPrecheckService.IsNestedPath(targetPath, sourcePath))
            {
                return BuildResult(sourcePath, targetPath, backupPath, false, "源路径与目标路径存在冲突或包含关系。");
            }

            if (!Directory.Exists(sourcePath) || DirectoryMeasureHelper.IsReparsePoint(sourcePath))
            {
                return BuildResult(sourcePath, targetPath, backupPath, false, "源目录不存在或已是联接目录。");
            }

            if (!Directory.Exists(targetPath) || !Directory.EnumerateFileSystemEntries(targetPath).Any())
            {
                return BuildResult(sourcePath, targetPath, backupPath, false, "目标目录不存在或为空，请先完成第一步安全复制。");
            }

            if (Directory.Exists(backupPath) || File.Exists(backupPath))
            {
                return BuildResult(sourcePath, targetPath, backupPath, false, "已存在历史备份目录，请先确认或清理后再切换。");
            }

            var srcNow = DirectoryMeasureHelper.Measure(sourcePath);
            var dstNow = DirectoryMeasureHelper.Measure(targetPath);
            if (srcNow.FileCount != dstNow.FileCount || srcNow.TotalBytes != dstNow.TotalBytes)
            {
                return BuildResult(sourcePath, targetPath, backupPath, false,
                    $"检测到源目录在复制后发生了新写入（源 {srcNow.FileCount} 文件 / {srcNow.TotalBytes} B，目标 {dstNow.FileCount} 文件 / {dstNow.TotalBytes} B）。为防止丢失新增数据，已拒绝切换，请先清理目标目录后重新执行第一步复制。");
            }

            Directory.Move(sourcePath, backupPath);

            try
            {
                _platformService.CreateDirectoryJunction(sourcePath, targetPath);

                _stateRepo.UpsertState(new MigrationStateRecordDto
                {
                    AppName = candidate.AppName,
                    DisplayName = candidate.DisplayName,
                    SourcePath = sourcePath,
                    TargetPath = targetPath,
                    BackupPath = backupPath,
                    State = "Switched",
                    Success = true,
                    Message = "已通过原生 NTFS 联接完成切换，原目录已保留为备份目录。",
                    UpdatedAtUtc = DateTime.UtcNow
                });

                return BuildResult(sourcePath, targetPath, backupPath, true, "目录联接已创建，原目录已安全备份（验证应用正常后再按需清理备份目录）。");
            }
            catch (Exception ex)
            {
                var restoreMsg = RestoreOnSwitchFailure(sourcePath, backupPath);
                return BuildResult(sourcePath, targetPath, backupPath, false, $"创建目录联接失败：{ex.Message}{restoreMsg}");
            }
        }
        catch (Exception ex)
        {
            return BuildResult(sourcePath, targetPath, backupPath, false, $"切换联接失败：{ex.Message}");
        }
    }

    private static string RestoreOnSwitchFailure(string sourcePath, string backupPath)
    {
        try
        {
            if (Directory.Exists(sourcePath) && DirectoryMeasureHelper.IsReparsePoint(sourcePath))
            {
                Directory.Delete(sourcePath);
            }

            if (Directory.Exists(backupPath) && !Directory.Exists(sourcePath))
            {
                Directory.Move(backupPath, sourcePath);
                return "；已自动恢复原目录。";
            }
        }
        catch (Exception ex)
        {
            return $"；自动恢复失败：{ex.Message}";
        }

        return string.Empty;
    }

    private static MigrationSwitchResultDto BuildResult(string src, string dst, string bak, bool ok, string msg) => new()
    {
        SourcePath = src,
        TargetPath = dst,
        BackupPath = bak,
        Success = ok,
        Message = msg
    };
}
