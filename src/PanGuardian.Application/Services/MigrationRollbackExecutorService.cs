using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Services;

public sealed class MigrationRollbackExecutorService : IMigrationRollbackExecutor
{
    private readonly ISystemPlatformService _platformService;
    private readonly IMigrationStateRepository _stateRepo;

    public MigrationRollbackExecutorService(ISystemPlatformService platformService, IMigrationStateRepository stateRepo)
    {
        _platformService = platformService;
        _stateRepo = stateRepo;
    }

    public MigrationRollbackResultDto Restore(MigrationCandidateDto candidate)
    {
        var sourcePath = Path.GetFullPath(candidate.SourcePath);
        var backupPath = sourcePath + ".pangd.backup";

        try
        {
            if (!_platformService.IsApplicationClosed(candidate.AppName))
            {
                return new MigrationRollbackResultDto
                {
                    SourcePath = sourcePath,
                    BackupPath = backupPath,
                    Success = false,
                    Message = $"检测到{candidate.AppName}仍在运行，请先退出应用再执行回滚。"
                };
            }

            if (!Directory.Exists(backupPath))
            {
                return new MigrationRollbackResultDto
                {
                    SourcePath = sourcePath,
                    BackupPath = backupPath,
                    Success = false,
                    Message = "未找到对应的备份目录，无法回滚。"
                };
            }

            if (Directory.Exists(sourcePath))
            {
                if (!DirectoryMeasureHelper.IsReparsePoint(sourcePath))
                {
                    return new MigrationRollbackResultDto
                    {
                        SourcePath = sourcePath,
                        BackupPath = backupPath,
                        Success = false,
                        Message = "当前原路径不是目录联接，为防止误删真实数据已拒绝自动回滚。"
                    };
                }

                Directory.Delete(sourcePath);
            }

            Directory.Move(backupPath, sourcePath);

            _stateRepo.UpsertState(new MigrationStateRecordDto
            {
                AppName = candidate.AppName,
                DisplayName = candidate.DisplayName,
                SourcePath = sourcePath,
                TargetPath = candidate.SuggestedTargetPath,
                BackupPath = backupPath,
                State = "RolledBack",
                Success = true,
                Message = "已成功回滚至原目录。",
                UpdatedAtUtc = DateTime.UtcNow
            });

            return new MigrationRollbackResultDto
            {
                SourcePath = sourcePath,
                BackupPath = backupPath,
                Success = true,
                Message = "已移除目录联接并恢复原目录。"
            };
        }
        catch (Exception ex)
        {
            return new MigrationRollbackResultDto
            {
                SourcePath = sourcePath,
                BackupPath = backupPath,
                Success = false,
                Message = $"回滚失败：{ex.Message}"
            };
        }
    }
}
