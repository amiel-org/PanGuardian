using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Adapters.Sources;

public sealed class WindowsSystemAdapter : ISourceAdapter
{
    public string SourceName => "系统缓存与组件";
    public string Badge => "分级清理";
    public int Priority => 10;

    public SourceUsageDto ScanUsage(CancellationToken cancellationToken = default)
    {
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var paths = new[]
        {
            Path.GetTempPath(),
            Path.Combine(sysRoot, "Windows", "Temp"),
            Path.Combine(sysRoot, "Windows", "SoftwareDistribution", "Download"),
            Path.Combine(sysRoot, "Windows", "Logs", "CBS"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CrashDumps")
        }.Distinct(StringComparer.OrdinalIgnoreCase);

        long total = 0;
        var denied = 0;
        foreach (var p in paths)
        {
            if (!Directory.Exists(p)) continue;
            var res = DirectoryMeasureHelper.Measure(p, cancellationToken);
            total += res.TotalBytes;
            denied += res.AccessDeniedCount;
        }

        return new SourceUsageDto
        {
            Name = SourceName,
            Badge = Badge,
            RiskLevel = "Safe",
            SizeBytes = total,
            PrimaryPath = Path.GetTempPath(),
            AccessDeniedCount = denied,
            RequiresAdmin = denied > 0,
            Description = "包含用户临时目录、Windows 临时目录、更新下载缓存、CBS 日志与崩溃转储。"
        };
    }

    public IReadOnlyList<CleanupCandidateDto> DiscoverCleanupCandidates(SystemHealthStatusDto health, CancellationToken cancellationToken = default)
    {
        var list = new List<CleanupCandidateDto>();
        var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        AddDirCandidate(list, "sys-user-temp", "A", "Safe", "系统临时文件", "用户临时目录 (%TEMP%)",
            Path.GetTempPath(), defaultSelected: true, requiresAdmin: false, blockedByReboot: false,
            "程序运行产生的临时文件，清理后保留目录本身，占用中文件自动跳过。", "", cancellationToken);

        var crashDumps = Path.Combine(localAppData, "CrashDumps");
        AddDirCandidate(list, "sys-crashdumps", "A", "Safe", "系统临时文件", "应用崩溃转储 (CrashDumps)",
            crashDumps, defaultSelected: true, requiresAdmin: false, blockedByReboot: false,
            "程序崩溃时生成的 .dmp 排错文件，日常使用可直接清理。", "", cancellationToken);

        var winTemp = Path.Combine(sysRoot, "Windows", "Temp");
        AddDirCandidate(list, "sys-win-temp", "C", "Review", "系统级缓存", "Windows 系统临时目录",
            winTemp, defaultSelected: false, requiresAdmin: true, blockedByReboot: false,
            "系统服务临时文件，部分文件需要管理员权限才能清理。",
            health.IsAdministrator ? "" : "当前非管理员权限，部分文件可能跳过。", cancellationToken);

        var wuDownload = Path.Combine(sysRoot, "Windows", "SoftwareDistribution", "Download");
        AddDirCandidate(list, "sys-wu-download", "C", "Review", "系统级缓存", "Windows 更新下载缓存",
            wuDownload, defaultSelected: false, requiresAdmin: true, blockedByReboot: health.IsAnyRebootPending,
            "已下载的 Windows 更新安装包缓存（SoftwareDistribution\\Download）。",
            health.IsAnyRebootPending
                ? "检测到系统存在待重启更新（RebootPending），当前已安全拦截，请先重启后再清理。"
                : "需要管理员权限；建议配合重启后的 DISM 组件清理。", cancellationToken);

        var winSxS = Path.Combine(sysRoot, "Windows", "WinSxS");
        if (Directory.Exists(winSxS))
        {
            var sxsRes = DirectoryMeasureHelper.Measure(winSxS, cancellationToken, maxFiles: 120_000);
            list.Add(new CleanupCandidateDto
            {
                Id = "sys-winsxs-dism",
                Category = "系统级缓存",
                Name = "Windows 组件存储 (WinSxS · 官方 DISM 清理)",
                FullPath = winSxS,
                Tier = "C",
                RiskLevel = "Review",
                IsDirectory = true,
                ClearContentsOnly = false,
                DefaultSelected = false,
                RequiresAdmin = true,
                BlockedByRebootPending = health.IsAnyRebootPending,
                IsDismAction = true,
                SizeBytes = sxsRes.TotalBytes,
                FileCount = sxsRes.FileCount,
                Description = "通过微软官方 DISM /StartComponentCleanup 安全清理旧组件（绝不直接删文件，也不启用不可逆的 /ResetBase）。",
                WarningNote = health.IsAnyRebootPending
                    ? "系统正处于待重启更新状态，请先重启电脑后再运行 DISM 清理。"
                    : "将弹出 UAC 管理员确认框，耗时 1–5 分钟。"
            });
        }

        return list;
    }

    private static void AddDirCandidate(
        List<CleanupCandidateDto> list,
        string id,
        string tier,
        string risk,
        string category,
        string name,
        string path,
        bool defaultSelected,
        bool requiresAdmin,
        bool blockedByReboot,
        string desc,
        string warn,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path)) return;
        var res = DirectoryMeasureHelper.Measure(path, cancellationToken);
        if (res.TotalBytes <= 0 && res.FileCount == 0) return;

        list.Add(new CleanupCandidateDto
        {
            Id = id,
            Tier = tier,
            RiskLevel = risk,
            Category = category,
            Name = name,
            FullPath = path,
            IsDirectory = true,
            ClearContentsOnly = true,
            DefaultSelected = defaultSelected && !blockedByReboot,
            RequiresAdmin = requiresAdmin,
            BlockedByRebootPending = blockedByReboot,
            SizeBytes = res.TotalBytes,
            FileCount = res.FileCount,
            LastModifiedUtc = res.LatestModifiedUtc,
            Description = desc,
            WarningNote = warn
        });
    }
}
