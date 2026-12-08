using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Services;

public sealed class SafetyGuard : ISafetyGuard
{
    private static readonly string[] SafeCacheFolderNames =
    [
        "Cache",
        "Code Cache",
        "GPUCache",
        "GrShaderCache",
        "ShaderCache",
        "Temp",
        "Logs",
        "Log",
        "CrashDumps",
        "npm-cache",
        "BrowserMetrics",
        "component_crx_cache"
    ];

    public bool IsProtectedPath(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return true;

        string normalized;
        try
        {
            normalized = Path.GetFullPath(fullPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return true;
        }

        var root = (Path.GetPathRoot(normalized) ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(normalized, root, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var userProfile = NormalizeOrEmpty(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        var protectedPersonalRoots = new[]
        {
            userProfile,
            NormalizeOrEmpty(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
            NormalizeOrEmpty(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
            NormalizeOrEmpty(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
            NormalizeOrEmpty(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)),
            NormalizeOrEmpty(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
        };

        foreach (var p in protectedPersonalRoots)
        {
            if (string.IsNullOrEmpty(p)) continue;
            if (string.Equals(normalized, p, StringComparison.OrdinalIgnoreCase)) return true;
        }

        var docs = NormalizeOrEmpty(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        var pics = NormalizeOrEmpty(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        if (IsInside(normalized, docs) || IsInside(normalized, pics))
        {
            return true;
        }

        var lower = normalized.Replace('/', '\\').ToLowerInvariant();
        if (lower.EndsWith(@":\windows")
            || lower.Contains(@"\windows\system32")
            || lower.Contains(@"\windows\syswow64")
            || lower.Contains(@"\windows\winsxs")
            || lower.Contains(@"\windows\installer")
            || lower.Contains(@"\windows\systemapps")
            || lower.Contains(@"\program files\windowsapps")
            || lower.Contains(@"\system volume information")
            || lower.Contains(@"\$recycle.bin")
            || lower.EndsWith(@":\boot")
            || lower.EndsWith(@":\recovery")
            || lower.EndsWith(@":\program files")
            || lower.EndsWith(@":\program files (x86)")
            || lower.EndsWith(@":\programdata")
            || lower.EndsWith(@":\users")
            || lower.Contains(@"\.ssh")
            || lower.Contains(@"\.gnupg")
            || lower.Contains(@"\.aws")
            || lower.Contains(@"\.kube"))
        {
            return true;
        }

        if ((lower.Contains("wechat files") || lower.Contains("xwechat_files")) &&
            (lower.EndsWith(@"\msg") || lower.Contains(@"\msg\") || lower.Contains(@"\db_storage")))
        {
            return true;
        }

        if (lower.Contains(@"\wxwork\") && (lower.Contains(@"\data\") && lower.EndsWith(".db")))
        {
            return true;
        }

        var leaf = lower.Split('\\', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? string.Empty;
        if (leaf.Equals("local storage", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("session storage", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("network", StringComparison.OrdinalIgnoreCase)
            || leaf.Equals("widevinecdm", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    public SafetyCheckResultDto EvaluateDeleteTarget(string fullPath, bool isDirectory, bool clearContentsOnly, SystemHealthStatusDto health)
    {
        if (IsProtectedPath(fullPath))
        {
            return new SafetyCheckResultDto
            {
                IsAllowed = false,
                EffectiveRiskLevel = "Protected",
                Reason = "命中本地红线保护区（系统核心目录、个人文档/图片、凭据目录、聊天数据库或登录态目录），已强制拦截删除。"
            };
        }

        var lower = fullPath.Replace('/', '\\').ToLowerInvariant();
        if (lower.Contains(@"\softwaredistribution\download") && health.IsAnyRebootPending)
        {
            return new SafetyCheckResultDto
            {
                IsAllowed = false,
                EffectiveRiskLevel = "Dangerous",
                Reason = "检测到系统处于待重启更新状态（RebootPending），禁止此时清理 Windows 更新缓存，请先重启电脑。"
            };
        }

        if (isDirectory && Directory.Exists(fullPath) && !IsExplicitSafeCacheTarget(fullPath))
        {
            if (ContainsBinaryKernelAtTopLevel(fullPath))
            {
                return new SafetyCheckResultDto
                {
                    IsAllowed = false,
                    EffectiveRiskLevel = "Dangerous",
                    Reason = "该目录包含 .exe/.dll 程序内核文件，禁止当作缓存整体清理；请仅针对其中的 Cache/Logs 子目录处理。"
                };
            }
        }

        return new SafetyCheckResultDto
        {
            IsAllowed = true,
            EffectiveRiskLevel = "Safe",
            Reason = "通过本地安全红线校验。"
        };
    }

    public SafetyCheckResultDto EvaluateArchiveTarget(string sourcePath, string archiveRoot)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || string.IsNullOrWhiteSpace(archiveRoot))
        {
            return new SafetyCheckResultDto { IsAllowed = false, EffectiveRiskLevel = "Dangerous", Reason = "源路径或归档目标路径为空。" };
        }

        var fullSrc = Path.GetFullPath(sourcePath);
        var fullDst = Path.GetFullPath(archiveRoot);
        if (string.Equals(fullSrc.TrimEnd('\\', '/'), fullDst.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            return new SafetyCheckResultDto { IsAllowed = false, EffectiveRiskLevel = "Dangerous", Reason = "源路径与归档目标路径相同。" };
        }

        if (IsInside(fullDst, fullSrc) || IsInside(fullSrc, fullDst))
        {
            return new SafetyCheckResultDto { IsAllowed = false, EffectiveRiskLevel = "Dangerous", Reason = "源路径与归档目录存在包含关系，已拦截以防递归移动。" };
        }

        return new SafetyCheckResultDto { IsAllowed = true, EffectiveRiskLevel = "Safe", Reason = "归档路径合法。" };
    }

    public AiDiagnosisResultDto EnforceOnAiDiagnosis(AiDiagnosisResultDto rawDiagnosis, DirectoryMetadataSummaryDto metadata, SystemHealthStatusDto health)
    {
        if (!rawDiagnosis.Success) return rawDiagnosis;

        var notes = new List<string>();
        var finalRisk = rawDiagnosis.AiRiskLevel;
        var overridden = false;

        if (IsProtectedPath(metadata.OriginalPath))
        {
            finalRisk = "Dangerous";
            overridden = true;
            notes.Add("本地红线拦截：该路径属于系统核心/个人文档/聊天数据库保护区，禁止直接删除。");
        }

        if (metadata.ContainsExecutableOrDll &&
            !IsExplicitSafeCacheTarget(metadata.OriginalPath) &&
            string.Equals(finalRisk, "Safe", StringComparison.OrdinalIgnoreCase))
        {
            finalRisk = rawDiagnosis.SafeToCleanSubpaths.Count > 0 ? "Review" : "Dangerous";
            overridden = true;
            notes.Add("本地红线拦截：目录内检测到 .exe/.dll 内核文件，已禁止将其判定为可整体安全删除（请仅清理其中的 Cache/Logs 子目录）。");
        }

        if (metadata.RelatedRunningProcesses.Count > 0 &&
            string.Equals(finalRisk, "Safe", StringComparison.OrdinalIgnoreCase))
        {
            finalRisk = "Review";
            overridden = true;
            notes.Add($"本地红线提示：检测到关联进程正在运行（{string.Join(", ", metadata.RelatedRunningProcesses)}），请先关闭应用再操作。");
        }

        var lower = metadata.OriginalPath.Replace('/', '\\').ToLowerInvariant();
        if (lower.Contains(@"\softwaredistribution\download") && health.IsAnyRebootPending)
        {
            finalRisk = "Dangerous";
            overridden = true;
            notes.Add("本地红线拦截：系统处于待重启状态（RebootPending），请先重启完成更新后再清理。");
        }

        var filteredSafeSubpaths = rawDiagnosis.SafeToCleanSubpaths
            .Where(sp =>
            {
                var subFull = Path.Combine(metadata.OriginalPath, sp);
                return !IsProtectedPath(subFull) && !sp.Contains("chromium", StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        return rawDiagnosis with
        {
            FinalRiskLevel = finalRisk,
            OverriddenBySafetyGuard = overridden,
            SafetyGuardNote = notes.Count == 0 ? "已通过本地安全红线二次核验。" : string.Join(" ", notes),
            SafeToCleanSubpaths = filteredSafeSubpaths
        };
    }

    private static bool IsExplicitSafeCacheTarget(string fullPath)
    {
        var lower = fullPath.Replace('/', '\\').ToLowerInvariant();
        var name = lower.Split('\\', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.EndsWith("-updater", StringComparison.OrdinalIgnoreCase) && lower.Contains(@"\appdata\local\")) return true;
        if (name.StartsWith(".previous-", StringComparison.OrdinalIgnoreCase)) return true;
        return SafeCacheFolderNames.Any(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsExplicitSafeCacheName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        return SafeCacheFolderNames.Any(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static bool ContainsBinaryKernelAtTopLevel(string dirPath)
    {
        try
        {
            var stack = new Stack<(string Path, int Depth)>();
            stack.Push((dirPath, 0));
            var checkedFiles = 0;

            while (stack.Count > 0 && checkedFiles < 400)
            {
                var (curr, depth) = stack.Pop();
                foreach (var f in Directory.EnumerateFiles(curr))
                {
                    checkedFiles++;
                    var ext = Path.GetExtension(f);
                    if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
                        ext.Equals(".sys", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    if (checkedFiles >= 400) break;
                }

                if (depth < 2)
                {
                    foreach (var d in Directory.EnumerateDirectories(curr))
                    {
                        var dn = Path.GetFileName(d);
                        if (IsExplicitSafeCacheName(dn)) continue;
                        stack.Push((d, depth + 1));
                    }
                }
            }
        }
        catch
        {
        }

        return false;
    }

    private static string NormalizeOrEmpty(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
        catch { return string.Empty; }
    }

    private static bool IsInside(string candidate, string parent)
    {
        if (string.IsNullOrEmpty(parent)) return false;
        var p = parent + Path.DirectorySeparatorChar;
        return candidate.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }
}
