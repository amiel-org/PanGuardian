using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Enums;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Services;

public sealed class WindowsScannerService : IScannerService
{
    private readonly IReadOnlyList<ISourceAdapter> _adapters;
    private readonly ISnapshotRepository _snapshotRepo;
    private readonly ISystemPlatformService _platformService;
    private readonly ISafetyGuard _safetyGuard;
    private readonly IStorageFormatter _formatter;

    public WindowsScannerService(
        IEnumerable<ISourceAdapter> adapters,
        ISnapshotRepository snapshotRepo,
        ISystemPlatformService platformService,
        ISafetyGuard safetyGuard,
        IStorageFormatter formatter)
    {
        _adapters = adapters.OrderBy(a => a.Priority).ToList();
        _snapshotRepo = snapshotRepo;
        _platformService = platformService;
        _safetyGuard = safetyGuard;
        _formatter = formatter;
    }

    public Task<DashboardSnapshotDto> ScanAsync(
        ScanMode mode = ScanMode.Quick,
        IProgress<ScanProgressDto>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ExecuteScan(mode, progress, cancellationToken), cancellationToken);
    }

    private DashboardSnapshotDto ExecuteScan(
        ScanMode mode,
        IProgress<ScanProgressDto>? progress,
        CancellationToken cancellationToken)
    {
        var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var drive = new DriveInfo(systemRoot);
        var health = _platformService.GetSystemHealth();

        var prevSnapshot = _snapshotRepo.GetLatestSnapshot();
        var prevSourceSizes = _snapshotRepo.GetPreviousSourceSizes();
        var prevDirSizes = _snapshotRepo.GetPreviousDirectorySizes();

        var totalSteps = _adapters.Count + 2;
        var completed = 0;

        progress?.Report(new ScanProgressDto
        {
            Stage = "正在扫描专项空间来源...",
            CompletedSteps = 0,
            TotalSteps = totalSteps
        });

        var sources = new List<SourceUsageDto>();
        foreach (var adapter in _adapters)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgressDto
            {
                Stage = $"正在扫描：{adapter.SourceName}",
                CompletedSteps = completed,
                TotalSteps = totalSteps
            });

            var usage = adapter.ScanUsage(cancellationToken);
            long? delta = prevSourceSizes.TryGetValue(usage.Name, out var oldSize)
                ? usage.SizeBytes - oldSize
                : null;

            sources.Add(usage with { DeltaBytes = delta });
            completed++;
        }

        progress?.Report(new ScanProgressDto
        {
            Stage = mode == ScanMode.Deep ? "正在执行深度目录穿透分析..." : "正在统计重点高占用目录...",
            CompletedSteps = completed,
            TotalSteps = totalSteps
        });

        var topDirs = ScanHotDirectories(systemRoot, mode, prevDirSizes, cancellationToken);
        completed++;

        progress?.Report(new ScanProgressDto
        {
            Stage = "正在检索大文件...",
            CompletedSteps = completed,
            TotalSteps = totalSteps
        });

        var largeFiles = ScanLargeFiles(cancellationToken);
        completed++;

        var usedBytes = drive.TotalSize - drive.AvailableFreeSpace;
        long? deltaUsed = prevSnapshot is not null ? usedBytes - prevSnapshot.UsedBytes : null;

        var suggestions = BuildSuggestions(sources, topDirs, health);
        var nowUtc = DateTime.UtcNow;

        var draft = new DashboardSnapshotDto
        {
            ScannedAtUtc = nowUtc,
            ScanMode = mode.ToString(),
            DriveName = drive.Name.TrimEnd('\\'),
            TotalBytes = drive.TotalSize,
            UsedBytes = usedBytes,
            FreeBytes = drive.AvailableFreeSpace,
            DeltaUsedBytesSincePrevious = deltaUsed,
            PreviousScanAtUtc = prevSnapshot?.ScannedAtUtc,
            SystemHealth = health,
            TopSources = sources.OrderByDescending(s => s.SizeBytes).ToList(),
            TopDirectories = topDirs,
            LargeFiles = largeFiles,
            Suggestions = suggestions
        };

        var snapshotId = _snapshotRepo.SaveSnapshot(draft);
        var recent = _snapshotRepo.GetRecentSnapshots(12);

        progress?.Report(new ScanProgressDto
        {
            Stage = "扫描完成",
            CompletedSteps = totalSteps,
            TotalSteps = totalSteps
        });

        return draft with
        {
            SnapshotId = snapshotId,
            RecentSnapshots = recent
        };
    }

    private IReadOnlyList<DirectoryNodeDto> ScanHotDirectories(
        string systemRoot,
        ScanMode mode,
        IReadOnlyDictionary<string, long> prevDirSizes,
        CancellationToken cancellationToken)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        var probeTargets = new List<(string Path, string Category, string Desc)>();

        void AddChildrenOf(string parent, string category, int limit)
        {
            if (!Directory.Exists(parent)) return;
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(parent).Take(limit))
                {
                    if (!DirectoryMeasureHelper.IsReparsePoint(dir))
                    {
                        probeTargets.Add((dir, category, $"{category} 子目录"));
                    }
                }
            }
            catch
            {
            }
        }

        AddChildrenOf(localAppData, "AppData\\Local", mode == ScanMode.Deep ? 80 : 35);
        AddChildrenOf(roamingAppData, "AppData\\Roaming", mode == ScanMode.Deep ? 60 : 25);

        if (Directory.Exists(userProfile))
        {
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(userProfile))
                {
                    var name = Path.GetFileName(dir);
                    if (name.StartsWith('.') || name.Equals("Desktop", StringComparison.OrdinalIgnoreCase) || name.Equals("Downloads", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!DirectoryMeasureHelper.IsReparsePoint(dir))
                        {
                            probeTargets.Add((dir, "用户目录", "用户主目录下的大占用文件夹"));
                        }
                    }
                }
            }
            catch
            {
            }
        }

        var systemHeavy = new (string Path, string Category, string Desc)[]
        {
            (Path.Combine(systemRoot, "Windows", "WinSxS"), "Windows 系统", "Windows 组件存储，建议使用官方 DISM 清理"),
            (Path.Combine(systemRoot, "Windows", "Installer"), "Windows 系统", "软件修复/卸载包缓存，禁止直接手动删除"),
            (Path.Combine(systemRoot, "Windows", "SoftwareDistribution", "Download"), "Windows 系统", "Windows 更新下载缓存"),
            (Path.Combine(systemRoot, "Windows", "Logs", "CBS"), "Windows 系统", "Windows 组件维护日志"),
            (Path.Combine(systemRoot, "hiberfil.sys"), "系统休眠文件", "休眠文件（需管理员 powercfg /h off 才能关闭）")
        };

        foreach (var item in systemHeavy)
        {
            if (Directory.Exists(item.Path) || File.Exists(item.Path))
            {
                probeTargets.Add(item);
            }
        }

        if (mode == ScanMode.Deep)
        {
            AddChildrenOf(Path.Combine(systemRoot, "Program Files"), "Program Files", 50);
            AddChildrenOf(Path.Combine(systemRoot, "Program Files (x86)"), "Program Files (x86)", 50);
        }

        var distinctTargets = probeTargets
            .GroupBy(t => t.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();

        int? maxFiles = mode == ScanMode.Quick ? 120_000 : null;
        var nodes = new System.Collections.Concurrent.ConcurrentBag<DirectoryNodeDto>();

        Parallel.ForEach(
            distinctTargets,
            new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 2, 6), CancellationToken = cancellationToken },
            target =>
            {
                var res = DirectoryMeasureHelper.Measure(target.Path, cancellationToken, maxFiles);
                if (res.TotalBytes < 30L * 1024 * 1024) return;

                var isProtected = _safetyGuard.IsProtectedPath(target.Path);
                long? delta = prevDirSizes.TryGetValue(target.Path, out var oldBytes)
                    ? res.TotalBytes - oldBytes
                    : null;

                nodes.Add(new DirectoryNodeDto
                {
                    Name = Path.GetFileName(target.Path),
                    FullPath = target.Path,
                    Category = target.Category,
                    RiskLevel = isProtected ? "Protected" : "Review",
                    RecommendedAction = isProtected ? "受保护（禁止直删）" : "可 AI 诊断 / 核对",
                    Description = target.Desc,
                    SizeBytes = res.TotalBytes,
                    DeltaBytes = delta,
                    FileCount = res.FileCount,
                    AccessDeniedCount = res.AccessDeniedCount,
                    RequiresAdmin = res.AccessDeniedCount > 0 || target.Category.StartsWith("Windows") || target.Category.StartsWith("Program Files"),
                    IsTruncated = res.IsTruncated,
                    IsProtected = isProtected,
                    LastModifiedUtc = res.LatestModifiedUtc
                });
            });

        return nodes.OrderByDescending(n => n.SizeBytes).Take(60).ToList();
    }

    private static IReadOnlyList<LargeFileDto> ScanLargeFiles(CancellationToken cancellationToken)
    {
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new (string Label, string Path)[]
        {
            ("桌面", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            ("下载", Path.Combine(userProfile, "Downloads"))
        };

        var results = new List<LargeFileDto>();
        foreach (var (label, root) in roots)
        {
            if (!Directory.Exists(root)) continue;
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var curr = stack.Pop();
                if (DirectoryMeasureHelper.IsReparsePoint(curr)) continue;

                try
                {
                    foreach (var f in Directory.EnumerateFiles(curr))
                    {
                        try
                        {
                            var info = new FileInfo(f);
                            if (info.Length >= 150L * 1024 * 1024)
                            {
                                results.Add(new LargeFileDto
                                {
                                    FileName = info.Name,
                                    FullPath = info.FullName,
                                    Category = label,
                                    SizeBytes = info.Length,
                                    LastModifiedAtUtc = info.LastWriteTimeUtc
                                });
                            }
                        }
                        catch
                        {
                        }
                    }

                    foreach (var d in Directory.EnumerateDirectories(curr))
                    {
                        if (!DirectoryMeasureHelper.IsReparsePoint(d)) stack.Push(d);
                    }
                }
                catch
                {
                }
            }
        }

        return results.OrderByDescending(f => f.SizeBytes).Take(15).ToList();
    }

    private IReadOnlyList<ActionSuggestionDto> BuildSuggestions(
        IReadOnlyList<SourceUsageDto> sources,
        IReadOnlyList<DirectoryNodeDto> topDirs,
        SystemHealthStatusDto health)
    {
        var list = new List<ActionSuggestionDto>();

        if (health.IsAnyRebootPending)
        {
            list.Add(new ActionSuggestionDto
            {
                Title = "系统存在待重启更新",
                Detail = "检测到 Windows Update / CBS 待重启标记，建议先重启电脑再执行更新缓存与 WinSxS 清理。",
                PrimaryActionLabel = "查看安全清理",
                TargetSection = "Cleanup",
                Severity = "Warning"
            });
        }

        var safeCacheSize = sources
            .Where(s => s.RiskLevel == "Safe")
            .Sum(s => s.SizeBytes);

        if (safeCacheSize >= 200L * 1024 * 1024)
        {
            list.Add(new ActionSuggestionDto
            {
                Title = $"优先清理安全缓存（约 {_formatter.FormatBytes(safeCacheSize)}）",
                Detail = "覆盖临时目录、浏览器真缓存、uv/npm/pip 等开发与 AI 工具缓存，支持清理前后实测空间核验。",
                PrimaryActionLabel = "前往安全清理",
                TargetSection = "Cleanup",
                Severity = "Safe"
            });
        }

        var wechatSize = sources
            .Where(s => s.Name is "微信" or "企业微信")
            .Sum(s => s.SizeBytes);

        if (wechatSize >= 1024L * 1024 * 1024)
        {
            list.Add(new ActionSuggestionDto
            {
                Title = $"迁移微信 / 企微媒体附件（共 {_formatter.FormatBytes(wechatSize)}）",
                Detail = "只搬迁图片/视频/文件附件目录，严格保护聊天记录数据库，支持目录联接与一键回滚。",
                PrimaryActionLabel = "前往迁移中心",
                TargetSection = "Migration",
                Severity = "Info"
            });
        }

        var unknownHeavy = topDirs.FirstOrDefault(d => !d.IsProtected && d.SizeBytes >= 500L * 1024 * 1024);
        if (unknownHeavy is not null)
        {
            list.Add(new ActionSuggestionDto
            {
                Title = $"用 AI 诊断高占用目录：{unknownHeavy.Name}",
                Detail = $"当前占用 {_formatter.FormatBytes(unknownHeavy.SizeBytes)}，可通过脱敏元数据让大模型区分“内核本体”与“真缓存”。",
                PrimaryActionLabel = "前往空间分析",
                TargetSection = "Space",
                Severity = "Info"
            });
        }

        if (list.Count == 0)
        {
            list.Add(new ActionSuggestionDto
            {
                Title = "当前状态良好，可按需深度扫描",
                Detail = "未发现超大安全缓存项，你可以运行深度扫描穿透 Program Files 和全部 AppData 子目录。",
                PrimaryActionLabel = "前往空间分析",
                TargetSection = "Space",
                Severity = "Safe"
            });
        }

        return list.Take(3).ToList();
    }
}
