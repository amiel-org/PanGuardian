using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Services;

public sealed class MigrationExecutorService : IMigrationExecutor
{
    private readonly IMigrationPrechecker _prechecker;
    private readonly IMigrationStateRepository _stateRepo;

    public MigrationExecutorService(IMigrationPrechecker prechecker, IMigrationStateRepository stateRepo)
    {
        _prechecker = prechecker;
        _stateRepo = stateRepo;
    }

    public MigrationExecutionResultDto ExecuteCopy(MigrationCandidateDto candidate, CancellationToken cancellationToken = default)
    {
        MigrationExecutionResultDto result;
        var backupPath = candidate.SourcePath + ".pangd.backup";

        try
        {
            var precheck = _prechecker.Check(candidate);
            if (!precheck.CanProceed)
            {
                result = new MigrationExecutionResultDto
                {
                    SourcePath = precheck.SourcePath,
                    TargetPath = precheck.TargetPath,
                    Success = false,
                    SourceBytes = precheck.RequiredBytes,
                    TargetBytes = 0,
                    Message = precheck.Message
                };
                SaveState(candidate, result, backupPath, "Failed");
                return result;
            }

            var createdNewTarget = !Directory.Exists(precheck.TargetPath);
            Directory.CreateDirectory(precheck.TargetPath);
            try
            {
                CopyDirectory(precheck.SourcePath, precheck.TargetPath, cancellationToken);
            }
            catch
            {
                if (createdNewTarget)
                {
                    try { Directory.Delete(precheck.TargetPath, recursive: true); } catch { }
                }
                throw;
            }

            var srcMeasure = DirectoryMeasureHelper.Measure(precheck.SourcePath, cancellationToken);
            var dstMeasure = DirectoryMeasureHelper.Measure(precheck.TargetPath, cancellationToken);
            var verified = srcMeasure.FileCount == dstMeasure.FileCount && srcMeasure.TotalBytes == dstMeasure.TotalBytes;

            result = new MigrationExecutionResultDto
            {
                SourcePath = precheck.SourcePath,
                TargetPath = precheck.TargetPath,
                Success = verified,
                SourceFileCount = srcMeasure.FileCount,
                TargetFileCount = dstMeasure.FileCount,
                SourceBytes = srcMeasure.TotalBytes,
                TargetBytes = dstMeasure.TotalBytes,
                Message = verified
                    ? "安全复制与完整性校验（文件数 + 字节数）通过，可执行第二步“切换联接”。"
                    : $"校验不一致：源 {srcMeasure.FileCount} 文件 / {srcMeasure.TotalBytes} B，目标 {dstMeasure.FileCount} 文件 / {dstMeasure.TotalBytes} B，请人工核查。"
            };

            SaveState(candidate, result, backupPath, verified ? "Copied" : "Failed");
            return result;
        }
        catch (Exception ex)
        {
            result = new MigrationExecutionResultDto
            {
                SourcePath = candidate.SourcePath,
                TargetPath = candidate.SuggestedTargetPath,
                Success = false,
                Message = $"复制失败：{ex.Message}"
            };
            SaveState(candidate, result, backupPath, "Failed");
            return result;
        }
    }

    private void SaveState(MigrationCandidateDto candidate, MigrationExecutionResultDto result, string backupPath, string state)
    {
        _stateRepo.UpsertState(new MigrationStateRecordDto
        {
            AppName = candidate.AppName,
            DisplayName = candidate.DisplayName,
            SourcePath = result.SourcePath,
            TargetPath = result.TargetPath,
            BackupPath = backupPath,
            State = state,
            Success = result.Success,
            SourceFileCount = result.SourceFileCount,
            TargetFileCount = result.TargetFileCount,
            SourceBytes = result.SourceBytes,
            TargetBytes = result.TargetBytes,
            Message = result.Message,
            UpdatedAtUtc = DateTime.UtcNow
        });
    }

    private static void CopyDirectory(string sourcePath, string targetPath, CancellationToken cancellationToken)
    {
        var stack = new Stack<string>();
        stack.Push(sourcePath);

        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = stack.Pop();
            if (DirectoryMeasureHelper.IsReparsePoint(current)) continue;

            var relDir = Path.GetRelativePath(sourcePath, current);
            var dstDir = relDir == "." ? targetPath : Path.Combine(targetPath, relDir);
            Directory.CreateDirectory(dstDir);

            foreach (var file in Directory.EnumerateFiles(current))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (DirectoryMeasureHelper.IsReparsePoint(file)) continue;
                var relFile = Path.GetRelativePath(sourcePath, file);
                var dstFile = Path.Combine(targetPath, relFile);
                Directory.CreateDirectory(Path.GetDirectoryName(dstFile)!);
                File.Copy(file, dstFile, overwrite: true);
            }

            foreach (var sub in Directory.EnumerateDirectories(current))
            {
                if (!DirectoryMeasureHelper.IsReparsePoint(sub)) stack.Push(sub);
            }
        }
    }
}
