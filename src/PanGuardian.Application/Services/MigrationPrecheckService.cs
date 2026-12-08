using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Services;

public sealed class MigrationPrecheckService : IMigrationPrechecker
{
    private const long MinSafetyBufferBytes = 1024L * 1024 * 1024;
    private readonly ISystemPlatformService _platformService;
    private readonly IStorageFormatter _formatter;

    public MigrationPrecheckService(ISystemPlatformService platformService, IStorageFormatter formatter)
    {
        _platformService = platformService;
        _formatter = formatter;
    }

    public MigrationPrecheckResultDto Check(MigrationCandidateDto candidate)
    {
        if (candidate.IsProtected)
        {
            return Fail(candidate, "该目录属于受保护区域（如聊天数据库或业务文档），禁止迁移。");
        }

        if (string.IsNullOrWhiteSpace(candidate.SourcePath) || string.IsNullOrWhiteSpace(candidate.SuggestedTargetPath))
        {
            return Fail(candidate, "源路径或目标路径为空。");
        }

        string sourcePath;
        string targetPath;
        try
        {
            sourcePath = Path.GetFullPath(candidate.SourcePath);
            targetPath = Path.GetFullPath(candidate.SuggestedTargetPath);
        }
        catch (Exception ex)
        {
            return Fail(candidate, $"路径格式无效：{ex.Message}");
        }

        if (PathsEqual(sourcePath, targetPath))
        {
            return Fail(candidate, "源路径与目标路径相同。");
        }

        if (IsNestedPath(sourcePath, targetPath) || IsNestedPath(targetPath, sourcePath))
        {
            return Fail(candidate, "源路径与目标路径存在包含关系，已拦截以防递归复制。");
        }

        if (!Directory.Exists(sourcePath))
        {
            return Fail(candidate, "源目录不存在。");
        }

        if (DirectoryMeasureHelper.IsReparsePoint(sourcePath))
        {
            return Fail(candidate, "源目录已经是目录联接，无需重复迁移。");
        }

        var requiredBytes = Math.Max(0, candidate.SizeBytes > 0 ? candidate.SizeBytes : DirectoryMeasureHelper.Measure(sourcePath).TotalBytes);
        var requiredWithBuffer = (long)(requiredBytes * 1.1) + MinSafetyBufferBytes;

        var targetRoot = Path.GetPathRoot(targetPath) ?? string.Empty;
        bool isNtfs = true;
        long availableBytes;
        try
        {
            var drive = new DriveInfo(targetRoot);
            if (!drive.IsReady)
            {
                return Fail(candidate, $"目标盘 {targetRoot} 未就绪。");
            }

            availableBytes = drive.AvailableFreeSpace;
            if (OperatingSystem.IsWindows())
            {
                isNtfs = string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex)
        {
            return Fail(candidate, $"无法读取目标盘信息：{ex.Message}");
        }

        var hasEnoughSpace = availableBytes >= requiredWithBuffer;
        var targetEmptyOrMissing = CheckTargetEmptyOrMissing(targetPath, out var targetAccessible);
        if (!targetAccessible)
        {
            return Fail(candidate, "无法访问或枚举目标目录。");
        }

        var isAppClosed = _platformService.IsApplicationClosed(candidate.AppName);
        var canProceed = isNtfs && hasEnoughSpace && targetEmptyOrMissing && isAppClosed;

        var message = canProceed
            ? "预检查全部通过（NTFS、空间余量、目标为空、进程已退出），可执行安全复制。"
            : BuildFailureReason(isNtfs, isAppClosed, hasEnoughSpace, targetEmptyOrMissing, requiredWithBuffer, availableBytes);

        return new MigrationPrecheckResultDto
        {
            SourcePath = sourcePath,
            TargetPath = targetPath,
            CanProceed = canProceed,
            TargetIsNtfs = isNtfs,
            HasEnoughSpace = hasEnoughSpace,
            TargetIsEmptyOrMissing = targetEmptyOrMissing,
            IsAppClosed = isAppClosed,
            RequiredBytes = requiredBytes,
            RequiredWithBufferBytes = requiredWithBuffer,
            AvailableBytes = availableBytes,
            Message = message
        };
    }

    private string BuildFailureReason(bool isNtfs, bool isAppClosed, bool hasEnoughSpace, bool targetEmpty, long needed, long available)
    {
        if (!isAppClosed) return "检测到对应软件仍在运行，请先完全退出后再执行迁移。";
        if (!isNtfs) return "目标盘不是 NTFS 文件系统，无法创建稳定的目录联接（Junction）。";
        if (!hasEnoughSpace) return $"目标盘空间不足：含安全余量需 {_formatter.FormatBytes(needed)}，当前可用 {_formatter.FormatBytes(available)}。";
        if (!targetEmpty) return "目标目录已存在文件，当前版本不会自动覆盖非空目录。";
        return "预检查未通过。";
    }

    private static MigrationPrecheckResultDto Fail(MigrationCandidateDto c, string msg) => new()
    {
        SourcePath = c.SourcePath,
        TargetPath = c.SuggestedTargetPath,
        CanProceed = false,
        Message = msg
    };

    private static bool CheckTargetEmptyOrMissing(string targetPath, out bool accessible)
    {
        accessible = true;
        if (!Directory.Exists(targetPath)) return true;
        try { return !Directory.EnumerateFileSystemEntries(targetPath).Any(); }
        catch { accessible = false; return false; }
    }

    internal static bool PathsEqual(string left, string right) =>
        string.Equals(
            left.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            right.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    internal static bool IsNestedPath(string parentPath, string candidatePath)
    {
        var p = parentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var c = candidatePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }
}
