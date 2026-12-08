using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Adapters.Sources;

public sealed class WeChatAdapter : ISourceAdapter
{
    public string SourceName => "微信";
    public string Badge => "建议迁移";
    public int Priority => 40;

    public SourceUsageDto ScanUsage(CancellationToken cancellationToken = default)
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var paths = new[]
        {
            Path.Combine(docs, "WeChat Files"),
            Path.Combine(docs, "xwechat_files"),
            Path.Combine(roaming, "Tencent", "WeChat"),
            Path.Combine(roaming, "Tencent", "xwechat")
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        long total = 0;
        var denied = 0;
        foreach (var p in paths)
        {
            var r = DirectoryMeasureHelper.Measure(p, cancellationToken);
            total += r.TotalBytes;
            denied += r.AccessDeniedCount;
        }

        return new SourceUsageDto
        {
            Name = SourceName,
            Badge = Badge,
            RiskLevel = "Review",
            SizeBytes = total,
            PrimaryPath = paths.FirstOrDefault(),
            AccessDeniedCount = denied,
            Description = "包含微信 3.x / 4.x 媒体附件与缓存；聊天数据库(Msg)默认受保护，优先走迁移中心搬迁媒体目录。"
        };
    }

    public IReadOnlyList<CleanupCandidateDto> DiscoverCleanupCandidates(SystemHealthStatusDto health, CancellationToken cancellationToken = default)
    {
        var list = new List<CleanupCandidateDto>();
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var cacheDirs = new[]
        {
            ("微信日志", Path.Combine(roaming, "Tencent", "WeChat", "log")),
            ("微信更新缓存", Path.Combine(roaming, "Tencent", "WeChat", "patch")),
            ("微信 4.x 日志", Path.Combine(roaming, "Tencent", "xwechat", "log"))
        };

        foreach (var (name, path) in cacheDirs)
        {
            if (!Directory.Exists(path)) continue;
            var res = DirectoryMeasureHelper.Measure(path, cancellationToken);
            if (res.TotalBytes < 5L * 1024 * 1024) continue;

            list.Add(new CleanupCandidateDto
            {
                Id = "wechat-" + Path.GetFileName(path),
                Tier = "B",
                RiskLevel = "Safe",
                Category = "即时通讯缓存",
                Name = name,
                FullPath = path,
                IsDirectory = true,
                ClearContentsOnly = true,
                DefaultSelected = false,
                SizeBytes = res.TotalBytes,
                FileCount = res.FileCount,
                LastModifiedUtc = res.LatestModifiedUtc,
                Description = "仅清理微信运行日志/更新补丁，绝不触碰聊天记录与附件。"
            });
        }

        return list;
    }
}

public sealed class WeComAdapter : ISourceAdapter
{
    public string SourceName => "企业微信";
    public string Badge => "建议迁移";
    public int Priority => 50;

    public SourceUsageDto ScanUsage(CancellationToken cancellationToken = default)
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var paths = new[]
        {
            Path.Combine(roaming, "Tencent", "WXWork"),
            Path.Combine(local, "Tencent", "WXWork"),
            Path.Combine(docs, "WXWork")
        }.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        long total = 0;
        var denied = 0;
        foreach (var p in paths)
        {
            var r = DirectoryMeasureHelper.Measure(p, cancellationToken);
            total += r.TotalBytes;
            denied += r.AccessDeniedCount;
        }

        return new SourceUsageDto
        {
            Name = SourceName,
            Badge = Badge,
            RiskLevel = "Review",
            SizeBytes = total,
            PrimaryPath = paths.FirstOrDefault(),
            AccessDeniedCount = denied,
            Description = "企业微信缓存与工作附件；业务文档与核心数据库默认保护，建议通过迁移中心处理。"
        };
    }

    public IReadOnlyList<CleanupCandidateDto> DiscoverCleanupCandidates(SystemHealthStatusDto health, CancellationToken cancellationToken = default)
    {
        var list = new List<CleanupCandidateDto>();
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var logPath = Path.Combine(roaming, "Tencent", "WXWork", "Log");
        if (Directory.Exists(logPath))
        {
            var res = DirectoryMeasureHelper.Measure(logPath, cancellationToken);
            if (res.TotalBytes >= 5L * 1024 * 1024)
            {
                list.Add(new CleanupCandidateDto
                {
                    Id = "wecom-logs",
                    Tier = "B",
                    RiskLevel = "Safe",
                    Category = "即时通讯缓存",
                    Name = "企业微信运行日志",
                    FullPath = logPath,
                    IsDirectory = true,
                    ClearContentsOnly = true,
                    DefaultSelected = false,
                    SizeBytes = res.TotalBytes,
                    FileCount = res.FileCount,
                    LastModifiedUtc = res.LatestModifiedUtc,
                    Description = "仅清理企业微信运行日志，不触碰聊天记录与工作文件。"
                });
            }
        }

        return list;
    }
}

public sealed class DesktopAndDownloadsAdapter : ISourceAdapter
{
    public string SourceName => "桌面与下载";
    public string Badge => "建议归档";
    public int Priority => 60;

    public SourceUsageDto ScanUsage(CancellationToken cancellationToken = default)
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

        long total = 0;
        foreach (var p in new[] { desktop, downloads }.Where(Directory.Exists))
        {
            total += DirectoryMeasureHelper.Measure(p, cancellationToken).TotalBytes;
        }

        return new SourceUsageDto
        {
            Name = SourceName,
            Badge = Badge,
            RiskLevel = "Review",
            SizeBytes = total,
            PrimaryPath = desktop,
            Description = "个人桌面与下载文件，仅提供手动归档到非系统盘，绝不纳入一键删除。"
        };
    }

    public IReadOnlyList<CleanupCandidateDto> DiscoverCleanupCandidates(SystemHealthStatusDto health, CancellationToken cancellationToken = default)
    {
        return [];
    }
}
