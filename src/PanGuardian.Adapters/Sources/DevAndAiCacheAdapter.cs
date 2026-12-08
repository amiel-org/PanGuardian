using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Adapters.Sources;

public sealed class DevAndAiCacheAdapter : ISourceAdapter
{
    private readonly string _userProfile;
    private readonly string _localAppData;

    public DevAndAiCacheAdapter(string? userProfileOverride = null, string? localAppDataOverride = null)
    {
        _userProfile = userProfileOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _localAppData = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    }

    public string SourceName => "开发与 AI 工具缓存";
    public string Badge => "可清理";
    public int Priority => 20;

    public SourceUsageDto ScanUsage(CancellationToken cancellationToken = default)
    {
        var candidates = DiscoverCleanupCandidates(new SystemHealthStatusDto(), cancellationToken);
        return new SourceUsageDto
        {
            Name = SourceName,
            Badge = Badge,
            RiskLevel = "Safe",
            SizeBytes = candidates.Sum(c => c.SizeBytes),
            PrimaryPath = candidates.OrderByDescending(c => c.SizeBytes).FirstOrDefault()?.FullPath,
            Description = "覆盖 uv、npm、pip、WinGet、Electron 更新包残留、旧运行时备份与历史日志。"
        };
    }

    public IReadOnlyList<CleanupCandidateDto> DiscoverCleanupCandidates(SystemHealthStatusDto health, CancellationToken cancellationToken = default)
    {
        var list = new List<CleanupCandidateDto>();

        TryAdd(list, "dev-uv-cache", "A", "Safe", "包管理器缓存", "uv Python 包缓存",
            Path.Combine(_localAppData, "uv", "cache"), defaultSelected: true, clearContentsOnly: true,
            "uv 下载的 Python wheel 缓存，删除后可随时重新拉取。", "", cancellationToken);

        TryAdd(list, "dev-npm-cache", "A", "Safe", "包管理器缓存", "npm 缓存 (npm-cache)",
            Path.Combine(_localAppData, "npm-cache"), defaultSelected: true, clearContentsOnly: true,
            "Node.js npm 下载缓存，不影响已安装项目依赖。", "", cancellationToken);

        TryAdd(list, "dev-pip-cache", "A", "Safe", "包管理器缓存", "pip 缓存",
            Path.Combine(_localAppData, "pip", "Cache"), defaultSelected: true, clearContentsOnly: true,
            "Python pip 下载缓存，清理安全。", "", cancellationToken);

        TryAdd(list, "dev-winget-cache", "A", "Safe", "安装包残留", "WinGet 安装包缓存",
            Path.Combine(_localAppData, "Microsoft", "WinGet", "Packages"), defaultSelected: false, clearContentsOnly: false,
            "WinGet 历史下载缓存（部分便携软件可能在此目录，请核对后清理）。", "若使用 WinGet 便携工具请谨慎勾选。", cancellationToken);

        var codexRuntimes = Path.Combine(_userProfile, ".cache", "codex-runtimes");
        if (Directory.Exists(codexRuntimes))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(codexRuntimes, ".previous-*"))
                {
                    TryAdd(list, "ai-codex-prev-" + Path.GetFileName(dir), "B", "Safe", "AI 工具冗余",
                        $"Codex 旧运行时备份 ({Path.GetFileName(dir)})", dir, defaultSelected: true, clearContentsOnly: false,
                        "升级后遗留的历史运行时备份，不影响当前主运行时。", "", cancellationToken);
                }
            }
            catch
            {
            }
        }

        if (Directory.Exists(_localAppData))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(_localAppData, "*-updater"))
                {
                    var name = Path.GetFileName(dir);
                    var res = DirectoryMeasureHelper.Measure(dir, cancellationToken);
                    if (res.TotalBytes < 20L * 1024 * 1024) continue;

                    var isRecent = res.LatestModifiedUtc.HasValue && (DateTime.UtcNow - res.LatestModifiedUtc.Value).TotalDays < 2;
                    list.Add(new CleanupCandidateDto
                    {
                        Id = "dev-updater-" + name,
                        Tier = "B",
                        RiskLevel = isRecent ? "Review" : "Safe",
                        Category = "安装包残留",
                        Name = $"桌面端更新包残留 ({name})",
                        FullPath = dir,
                        IsDirectory = true,
                        ClearContentsOnly = true,
                        DefaultSelected = !isRecent,
                        SizeBytes = res.TotalBytes,
                        FileCount = res.FileCount,
                        LastModifiedUtc = res.LatestModifiedUtc,
                        Description = "桌面应用自动更新下载的安装包残留，安装完成后通常无需保留。",
                        WarningNote = isRecent ? "最近 48 小时内有更新写入，可能正等待重启安装，建议核对后再清。" : ""
                    });
                }
            }
            catch
            {
            }
        }

        var wbExtLogs = Path.Combine(_localAppData, "WorkBuddyExtension", "Logs");
        TryAdd(list, "ai-wb-ext-logs", "B", "Safe", "历史日志", "WorkBuddyExtension 历史日志",
            wbExtLogs, defaultSelected: true, clearContentsOnly: true,
            "仅清理 Logs 日志目录，保留 Data 扩展配置数据。", "", cancellationToken);

        var chromiumSnapshots = Path.Combine(_userProfile, ".chromium-browser-snapshots");
        TryAdd(list, "dev-chromium-snapshots", "B", "Review", "开发工具残留", "Chromium 浏览器快照 (.chromium-browser-snapshots)",
            chromiumSnapshots, defaultSelected: false, clearContentsOnly: false,
            "Puppeteer/自动化测试下载的离线浏览器快照，若长期不用可清理。", "清理前请确认无本地脚本依赖此路径。", cancellationToken);

        return list.OrderByDescending(x => x.SizeBytes).ToList();
    }

    private static void TryAdd(
        List<CleanupCandidateDto> list,
        string id,
        string tier,
        string risk,
        string category,
        string name,
        string path,
        bool defaultSelected,
        bool clearContentsOnly,
        string desc,
        string warn,
        CancellationToken cancellationToken)
    {
        if (!Directory.Exists(path)) return;
        var res = DirectoryMeasureHelper.Measure(path, cancellationToken);
        if (res.TotalBytes < 1024 * 1024) return;

        list.Add(new CleanupCandidateDto
        {
            Id = id,
            Tier = tier,
            RiskLevel = risk,
            Category = category,
            Name = name,
            FullPath = path,
            IsDirectory = true,
            ClearContentsOnly = clearContentsOnly,
            DefaultSelected = defaultSelected,
            SizeBytes = res.TotalBytes,
            FileCount = res.FileCount,
            LastModifiedUtc = res.LatestModifiedUtc,
            Description = desc,
            WarningNote = warn
        });
    }
}
