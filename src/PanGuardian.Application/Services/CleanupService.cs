using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Services;

public sealed class CleanupService : ICleanupService
{
    private readonly IReadOnlyList<ISourceAdapter> _adapters;
    private readonly ISafetyGuard _safetyGuard;
    private readonly ISystemPlatformService _platformService;
    private readonly ISnapshotRepository _snapshotRepo;
    private readonly IStorageFormatter _formatter;

    public CleanupService(
        IEnumerable<ISourceAdapter> adapters,
        ISafetyGuard safetyGuard,
        ISystemPlatformService platformService,
        ISnapshotRepository snapshotRepo,
        IStorageFormatter formatter)
    {
        _adapters = adapters.OrderBy(a => a.Priority).ToList();
        _safetyGuard = safetyGuard;
        _platformService = platformService;
        _snapshotRepo = snapshotRepo;
        _formatter = formatter;
    }

    public Task<IReadOnlyList<CleanupCandidateDto>> ScanCandidatesAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<CleanupCandidateDto>>(() =>
        {
            var health = _platformService.GetSystemHealth();
            var list = new List<CleanupCandidateDto>();

            foreach (var adapter in _adapters)
            {
                cancellationToken.ThrowIfCancellationRequested();
                list.AddRange(adapter.DiscoverCleanupCandidates(health, cancellationToken));
            }

            return list
                .OrderBy(c => c.Tier)
                .ThenByDescending(c => c.SizeBytes)
                .ToList();
        }, cancellationToken);
    }

    public Task<CleanupExecutionResultDto> ExecuteCleanupAsync(
        IEnumerable<CleanupCandidateDto> selectedCandidates,
        bool permanentDeleteDirectly,
        IProgress<ScanProgressDto>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var items = selectedCandidates.ToList();
            if (items.Count == 0)
            {
                return new CleanupExecutionResultDto
                {
                    Success = false,
                    Summary = "未选择任何清理项。"
                };
            }

            var health = _platformService.GetSystemHealth();
            var driveAnchor = items[0].FullPath;
            var driveFreeBefore = _platformService.GetDriveAvailableFreeBytes(driveAnchor);

            var outcomes = new List<CleanupItemOutcomeDto>();
            var succeeded = 0;
            var failed = 0;
            var blocked = 0;

            for (var i = 0; i < items.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = items[i];
                progress?.Report(new ScanProgressDto
                {
                    Stage = $"正在处理 ({i + 1}/{items.Count})：{item.Name}",
                    CurrentPath = item.FullPath,
                    CompletedSteps = i,
                    TotalSteps = items.Count
                });

                if (item.IsDismAction)
                {
                    if (health.IsAnyRebootPending)
                    {
                        blocked++;
                        outcomes.Add(new CleanupItemOutcomeDto
                        {
                            Name = item.Name,
                            Path = item.FullPath,
                            Success = false,
                            BlockedBySafetyGuard = true,
                            SizeBeforeBytes = item.SizeBytes,
                            SizeAfterBytes = item.SizeBytes,
                            Message = "系统存在待重启更新，已拦截 DISM 清理，请先重启电脑。"
                        });
                        continue;
                    }

                    var dismBefore = DirectoryMeasureHelper.Measure(item.FullPath, cancellationToken, maxFiles: 120_000).TotalBytes;
                    var (ok, msg) = _platformService.RunElevatedDismComponentCleanup();
                    var dismAfter = DirectoryMeasureHelper.Measure(item.FullPath, cancellationToken, maxFiles: 120_000).TotalBytes;
                    if (ok) succeeded++; else failed++;
                    outcomes.Add(new CleanupItemOutcomeDto
                    {
                        Name = item.Name,
                        Path = item.FullPath,
                        Success = ok,
                        SizeBeforeBytes = dismBefore,
                        SizeAfterBytes = dismAfter,
                        Message = msg
                    });
                    _snapshotRepo.RecordCleanupAudit(item.Name, item.FullPath, dismBefore, dismAfter, ok, msg);
                    continue;
                }

                var safety = _safetyGuard.EvaluateDeleteTarget(item.FullPath, item.IsDirectory, item.ClearContentsOnly, health);
                if (!safety.IsAllowed)
                {
                    blocked++;
                    outcomes.Add(new CleanupItemOutcomeDto
                    {
                        Name = item.Name,
                        Path = item.FullPath,
                        Success = false,
                        BlockedBySafetyGuard = true,
                        SizeBeforeBytes = item.SizeBytes,
                        SizeAfterBytes = item.SizeBytes,
                        Message = safety.Reason
                    });
                    _snapshotRepo.RecordCleanupAudit(item.Name, item.FullPath, item.SizeBytes, item.SizeBytes, false, safety.Reason);
                    continue;
                }

                var beforeBytes = DirectoryMeasureHelper.Measure(item.FullPath, cancellationToken).TotalBytes;
                var itemMessage = string.Empty;
                var itemSuccess = false;

                try
                {
                    if (item.IsDirectory && Directory.Exists(item.FullPath))
                    {
                        if (item.ClearContentsOnly)
                        {
                            ClearDirectoryContentsSafely(item.FullPath, permanentDeleteDirectly, cancellationToken);
                        }
                        else if (permanentDeleteDirectly)
                        {
                            _platformService.DeletePermanently(item.FullPath, isDirectory: true);
                        }
                        else
                        {
                            _platformService.MoveToRecycleBin(item.FullPath, isDirectory: true);
                        }
                    }
                    else if (File.Exists(item.FullPath))
                    {
                        if (permanentDeleteDirectly)
                        {
                            _platformService.DeletePermanently(item.FullPath, isDirectory: false);
                        }
                        else
                        {
                            _platformService.MoveToRecycleBin(item.FullPath, isDirectory: false);
                        }
                    }

                    itemSuccess = true;
                }
                catch (Exception ex)
                {
                    itemMessage = $"部分或全部清理失败：{ex.Message}";
                }

                var afterBytes = DirectoryMeasureHelper.Measure(item.FullPath, cancellationToken).TotalBytes;
                var verifiedReleased = Math.Max(0, beforeBytes - afterBytes);

                if (beforeBytes > 0 && verifiedReleased == 0 && itemSuccess)
                {
                    itemSuccess = false;
                    itemMessage = "实测目录占用未下降（可能因权限不足或文件正被占用）。";
                }
                else if (itemSuccess)
                {
                    itemMessage = $"实测释放 {_formatter.FormatBytes(verifiedReleased)}（清理前 {_formatter.FormatBytes(beforeBytes)} → 清理后 {_formatter.FormatBytes(afterBytes)}）。";
                }

                if (itemSuccess) succeeded++; else failed++;

                outcomes.Add(new CleanupItemOutcomeDto
                {
                    Name = item.Name,
                    Path = item.FullPath,
                    Success = itemSuccess,
                    SizeBeforeBytes = beforeBytes,
                    SizeAfterBytes = afterBytes,
                    Message = itemMessage
                });

                _snapshotRepo.RecordCleanupAudit(item.Name, item.FullPath, beforeBytes, afterBytes, itemSuccess, itemMessage);
            }

            var driveFreeAfter = _platformService.GetDriveAvailableFreeBytes(driveAnchor);
            var targetVerifiedTotal = outcomes.Sum(o => o.VerifiedReleasedBytes);
            var driveNetDelta = driveFreeAfter - driveFreeBefore;

            var summary = permanentDeleteDirectly
                ? $"处理完成：成功 {succeeded} 项，失败 {failed} 项，红线拦截 {blocked} 项。目标目录实测释放 {_formatter.FormatBytes(targetVerifiedTotal)}，磁盘可用空间净变化 {_formatter.FormatSignedBytes(driveNetDelta)}（未触碰你回收站中的原有文件）。"
                : $"处理完成：成功 {succeeded} 项，失败 {failed} 项，红线拦截 {blocked} 项。目标目录实测移出 {_formatter.FormatBytes(targetVerifiedTotal)} 至回收站（可随时还原；清空回收站后正式释放空间）。";

            return new CleanupExecutionResultDto
            {
                Success = succeeded > 0 && failed == 0,
                PermanentDeleteMode = permanentDeleteDirectly,
                DriveFreeBeforeBytes = driveFreeBefore,
                DriveFreeAfterBytes = driveFreeAfter,
                TargetVerifiedReleasedBytes = targetVerifiedTotal,
                SucceededCount = succeeded,
                FailedCount = failed,
                BlockedCount = blocked,
                Summary = summary,
                Outcomes = outcomes
            };
        }, cancellationToken);
    }

    public Task<CleanupExecutionResultDto> ArchiveFolderOldFilesAsync(
        string folderLabel,
        string sourceFolder,
        string targetDriveRoot,
        int minAgeDays,
        long minSizeBytes,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (!Directory.Exists(sourceFolder))
            {
                return new CleanupExecutionResultDto { Success = false, Summary = $"源目录不存在：{sourceFolder}" };
            }

            if (string.IsNullOrWhiteSpace(targetDriveRoot) || !Directory.Exists(targetDriveRoot))
            {
                return new CleanupExecutionResultDto { Success = false, Summary = "未选择有效的非系统盘归档目标。" };
            }

            var archiveRoot = Path.Combine(targetDriveRoot, "PanGuardianArchive", folderLabel, DateTime.Now.ToString("yyyy-MM"));
            var safety = _safetyGuard.EvaluateArchiveTarget(sourceFolder, archiveRoot);
            if (!safety.IsAllowed)
            {
                return new CleanupExecutionResultDto { Success = false, BlockedCount = 1, Summary = safety.Reason };
            }

            var cutoff = DateTime.UtcNow.AddDays(-Math.Max(1, minAgeDays));
            var candidates = new List<FileInfo>();

            foreach (var file in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (DirectoryMeasureHelper.IsReparsePoint(file)) continue;
                    var fi = new FileInfo(file);
                    if (fi.LastWriteTimeUtc <= cutoff && fi.Length >= minSizeBytes)
                    {
                        candidates.Add(fi);
                    }
                }
                catch
                {
                }
            }

            if (candidates.Count == 0)
            {
                return new CleanupExecutionResultDto
                {
                    Success = true,
                    Summary = $"{folderLabel}中没有满足条件（超过 {minAgeDays} 天且 ≥ {_formatter.FormatBytes(minSizeBytes)}）的文件。"
                };
            }

            var totalNeeded = candidates.Sum(f => f.Length);
            var targetFree = _platformService.GetDriveAvailableFreeBytes(targetDriveRoot);
            const long safetyBuffer = 1024L * 1024 * 1024;
            if (targetFree < totalNeeded + safetyBuffer)
            {
                return new CleanupExecutionResultDto
                {
                    Success = false,
                    Summary = $"目标盘剩余空间不足（需要 {_formatter.FormatBytes(totalNeeded)} + 1 GB 余量，当前可用 {_formatter.FormatBytes(targetFree)}）。"
                };
            }

            Directory.CreateDirectory(archiveRoot);
            var driveFreeBefore = _platformService.GetDriveAvailableFreeBytes(sourceFolder);
            var outcomes = new List<CleanupItemOutcomeDto>();
            var okCount = 0;
            var failCount = 0;

            foreach (var fi in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var beforeSize = fi.Length;
                var dest = EnsureUniquePath(Path.Combine(archiveRoot, fi.Name));
                try
                {
                    File.Copy(fi.FullName, dest, overwrite: false);
                    var destInfo = new FileInfo(dest);
                    if (!destInfo.Exists || destInfo.Length != beforeSize)
                    {
                        try { File.Delete(dest); } catch { }
                        throw new IOException("归档目标文件大小校验不一致，已取消删除源文件。");
                    }

                    File.Delete(fi.FullName);
                    okCount++;
                    outcomes.Add(new CleanupItemOutcomeDto
                    {
                        Name = fi.Name,
                        Path = fi.FullName,
                        Success = true,
                        SizeBeforeBytes = beforeSize,
                        SizeAfterBytes = 0,
                        Message = $"已校验归档至 {dest}"
                    });
                }
                catch (Exception ex)
                {
                    failCount++;
                    outcomes.Add(new CleanupItemOutcomeDto
                    {
                        Name = fi.Name,
                        Path = fi.FullName,
                        Success = false,
                        SizeBeforeBytes = beforeSize,
                        SizeAfterBytes = beforeSize,
                        Message = $"归档失败：{ex.Message}"
                    });
                }
            }

            var driveFreeAfter = _platformService.GetDriveAvailableFreeBytes(sourceFolder);
            var released = outcomes.Sum(o => o.VerifiedReleasedBytes);
            return new CleanupExecutionResultDto
            {
                Success = okCount > 0 && failCount == 0,
                DriveFreeBeforeBytes = driveFreeBefore,
                DriveFreeAfterBytes = driveFreeAfter,
                TargetVerifiedReleasedBytes = released,
                SucceededCount = okCount,
                FailedCount = failCount,
                Summary = $"已完成{folderLabel}归档：成功 {okCount} 个，失败 {failCount} 个，共迁出 {_formatter.FormatBytes(released)} 至 {archiveRoot}。",
                Outcomes = outcomes
            };
        }, cancellationToken);
    }

    private void ClearDirectoryContentsSafely(string directoryPath, bool permanentDeleteDirectly, CancellationToken cancellationToken)
    {
        foreach (var dir in Directory.EnumerateDirectories(directoryPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DirectoryMeasureHelper.IsReparsePoint(dir)) continue;
            try
            {
                if (permanentDeleteDirectly) _platformService.DeletePermanently(dir, isDirectory: true);
                else _platformService.MoveToRecycleBin(dir, isDirectory: true);
            }
            catch
            {
            }
        }

        foreach (var file in Directory.EnumerateFiles(directoryPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DirectoryMeasureHelper.IsReparsePoint(file)) continue;
            try
            {
                if (permanentDeleteDirectly) _platformService.DeletePermanently(file, isDirectory: false);
                else _platformService.MoveToRecycleBin(file, isDirectory: false);
            }
            catch
            {
            }
        }
    }

    private static string EnsureUniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var i = 1;
        while (true)
        {
            var candidate = Path.Combine(dir, $"{name}_{i}{ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            i++;
        }
    }
}
