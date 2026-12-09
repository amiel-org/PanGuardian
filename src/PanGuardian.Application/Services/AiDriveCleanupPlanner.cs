using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Services;

/// <summary>
/// Converts AI output into a local allow-list. AI may select scanned candidate IDs or
/// explicitly named cache children of scanned directories; it cannot supply arbitrary paths.
/// </summary>
public sealed class AiDriveCleanupPlanner
{
    private static readonly HashSet<string> AiCleanableFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", "tmp", "Temp", "Cache", ".cache", "Code Cache", "GPUCache",
        "GrShaderCache", "ShaderCache", "Logs", "Log", "CrashDumps", "npm-cache",
        "BrowserMetrics", "component_crx_cache"
    };

    private readonly ISafetyGuard _safetyGuard;

    public AiDriveCleanupPlanner(ISafetyGuard safetyGuard) => _safetyGuard = safetyGuard;

    public AiDriveCleanupPlanDto Build(
        AiDriveDiagnosisDto diagnosis,
        IReadOnlyList<CleanupCandidateDto> discoveredCandidates,
        SystemHealthStatusDto health)
        => Build(diagnosis, snapshot: null, discoveredCandidates, health);

    public AiDriveCleanupPlanDto Build(
        AiDriveDiagnosisDto diagnosis,
        DashboardSnapshotDto? snapshot,
        IReadOnlyList<CleanupCandidateDto> discoveredCandidates,
        SystemHealthStatusDto health)
    {
        if (!diagnosis.Success)
        {
            return new AiDriveCleanupPlanDto
            {
                Success = false,
                ErrorMessage = diagnosis.ErrorMessage,
                RawRequestPreview = diagnosis.RawRequestPreview
            };
        }

        var discovered = discoveredCandidates
            .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var accepted = new List<CleanupCandidateDto>();
        var notes = new List<string>();
        var acceptedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in diagnosis.AutoCleanupCandidateIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!discovered.TryGetValue(id, out var item))
            {
                notes.Add($"已忽略模型引用的未知候选 ID：{id}");
                continue;
            }

            if (!Directory.Exists(item.FullPath) && !File.Exists(item.FullPath) && !item.IsDismAction)
            {
                notes.Add($"已跳过失效候选项：{item.Name}（路径已不存在）");
                continue;
            }

            if (item.IsArchiveOnly || item.IsDismAction || item.RequiresAdmin || item.Tier.Equals("C", StringComparison.OrdinalIgnoreCase))
            {
                notes.Add($"已保留为人工处理：{item.Name}（系统级、管理员、DISM 或归档操作不进入 AI 自动清理）");
                continue;
            }

            if (item.BlockedByRebootPending || item.RiskLevel.Equals("Dangerous", StringComparison.OrdinalIgnoreCase))
            {
                notes.Add($"已拦截高风险候选项：{item.Name}");
                continue;
            }

            var safety = _safetyGuard.EvaluateDeleteTarget(item.FullPath, item.IsDirectory, item.ClearContentsOnly, health);
            if (!safety.IsAllowed)
            {
                notes.Add($"本地红线否决：{item.Name}——{safety.Reason}");
                continue;
            }

            var normalizedPath = NormalizePath(item.FullPath);
            if (!acceptedPaths.Add(normalizedPath)) continue;
            accepted.Add(item with
            {
                DefaultSelected = true,
                Description = $"AI 整盘方案：{item.Description}"
            });
        }

        if (snapshot is not null)
        {
            AddScannedDirectoryCacheActions(snapshot, diagnosis, discoveredCandidates, accepted, acceptedPaths, notes, health);
        }

        if (accepted.Count == 0)
        {
            notes.Add("AI 本次没有给出可自动执行的清理项；目录建议仍可供人工复查，不会自动删除。");
        }

        return new AiDriveCleanupPlanDto
        {
            Success = true,
            OverallSummary = diagnosis.OverallSummary,
            Strategy = diagnosis.Strategy,
            ExecutableCandidates = accepted,
            DirectoryAdvice = diagnosis.DirectoryAdvice,
            Warnings = diagnosis.Warnings,
            ValidationNotes = notes,
            RawRequestPreview = diagnosis.RawRequestPreview
        };
    }

    private void AddScannedDirectoryCacheActions(
        DashboardSnapshotDto snapshot,
        AiDriveDiagnosisDto diagnosis,
        IReadOnlyList<CleanupCandidateDto> discoveredCandidates,
        List<CleanupCandidateDto> accepted,
        HashSet<string> acceptedPaths,
        List<string> notes,
        SystemHealthStatusDto health)
    {
        var directories = snapshot.TopDirectories
            .OrderByDescending(x => x.SizeBytes)
            .Take(30)
            .Select((x, index) => new { Id = $"D{index + 1:000}", Node = x })
            .ToDictionary(x => x.Id, x => x.Node, StringComparer.OrdinalIgnoreCase);

        foreach (var advice in diagnosis.DirectoryAdvice)
        {
            if (advice.SafeToCleanSubpaths.Count == 0) continue;
            if (!directories.TryGetValue(advice.DirectoryId, out var parent))
            {
                notes.Add($"已忽略未知目录 ID：{advice.DirectoryId}");
                continue;
            }
            if (parent.IsProtected)
            {
                notes.Add($"已拦截受保护目录的 AI 子项建议：{parent.FullPath}");
                continue;
            }

            foreach (var rawName in advice.SafeToCleanSubpaths.Take(10))
            {
                var name = rawName.Trim();
                if (!AiCleanableFolderNames.Contains(name)
                    || name is "." or ".."
                    || name.Contains('\\') || name.Contains('/') || Path.IsPathRooted(name))
                {
                    notes.Add($"已拒绝非白名单缓存子目录：{parent.Name} → {rawName}");
                    continue;
                }

                string child;
                try { child = Path.GetFullPath(Path.Combine(parent.FullPath, name)); }
                catch { notes.Add($"已拒绝无效子目录：{parent.Name} → {rawName}"); continue; }

                if (!child.StartsWith(NormalizePath(parent.FullPath) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add($"已拒绝越界路径：{child}");
                    continue;
                }
                if (!Directory.Exists(child)) continue;
                if (DirectoryMeasureHelper.IsReparsePoint(child))
                {
                    notes.Add($"已拒绝目录联接/重解析点：{child}");
                    continue;
                }

                var normalizedChild = NormalizePath(child);
                if (acceptedPaths.Contains(normalizedChild)) continue;
                if (discoveredCandidates.Any(x => NormalizePath(x.FullPath).Equals(normalizedChild, StringComparison.OrdinalIgnoreCase)))
                {
                    notes.Add($"已阻止动态子项绕过现有候选校验：{child}");
                    continue;
                }

                var safety = _safetyGuard.EvaluateDeleteTarget(child, isDirectory: true, clearContentsOnly: true, health);
                if (!safety.IsAllowed)
                {
                    notes.Add($"本地红线否决 AI 子项：{child}——{safety.Reason}");
                    continue;
                }

                var measured = DirectoryMeasureHelper.Measure(child, CancellationToken.None, maxFiles: 120_000);
                if (measured.TotalBytes <= 0) continue;
                acceptedPaths.Add(normalizedChild);
                accepted.Add(new CleanupCandidateDto
                {
                    Id = $"ai-{advice.DirectoryId}-{name}".ToLowerInvariant(),
                    Category = "AI 识别的明确缓存",
                    Name = $"{parent.Name} / {name}",
                    FullPath = child,
                    Tier = "B",
                    RiskLevel = "Safe",
                    IsDirectory = true,
                    ClearContentsOnly = true,
                    DefaultSelected = true,
                    SizeBytes = measured.TotalBytes,
                    FileCount = measured.FileCount,
                    LastModifiedUtc = measured.LatestModifiedUtc,
                    Description = $"AI 整盘分析在已扫描目录 {parent.FullPath} 下识别的可重建缓存。{advice.Summary}"
                });
            }
        }
    }

    private static string NormalizePath(string path)
        => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
}
