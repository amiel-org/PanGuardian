using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.App.ViewModels;

public abstract class NotifyObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class SourceRowViewModel
{
    public required string Name { get; init; }
    public required string Badge { get; init; }
    public required string SizeText { get; init; }
    public required string DeltaText { get; init; }
    public required string Description { get; init; }
    public string PrimaryPath { get; init; } = string.Empty;
    public double RatioPercent { get; init; }
}

public sealed class DirectoryRowViewModel
{
    public required DirectoryNodeDto Raw { get; init; }
    public required string Name { get; init; }
    public required string Category { get; init; }
    public required string FullPath { get; init; }
    public required string SizeText { get; init; }
    public required string DeltaText { get; init; }
    public required string StatusText { get; init; }
    public required string Description { get; init; }
    public long FileCount { get; init; }
}

public sealed class CleanupRowViewModel : NotifyObject
{
    private bool _isSelected;

    public required CleanupCandidateDto Raw { get; init; }
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public required string TierLabel { get; init; }
    public required string Category { get; init; }
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required string SizeText { get; init; }
    public required string Description { get; init; }
    public string WarningNote { get; init; } = string.Empty;
    public string DisplayNote => string.IsNullOrWhiteSpace(WarningNote) ? Description : $"{Description}  [注意：{WarningNote}]";
    public bool CanSelect => !Raw.BlockedByRebootPending;
}

public sealed class MigrationRowViewModel
{
    public required MigrationCandidateDto Raw { get; init; }
    public required string AppName { get; init; }
    public required string DisplayName { get; init; }
    public required string SourcePath { get; init; }
    public required string TargetPath { get; init; }
    public required string SizeText { get; init; }
    public required string StatusLabel { get; init; }
    public required string ProcessStatusText { get; init; }
    public required string Reason { get; init; }
    public bool CanCopy { get; init; }
    public bool CanSwitch { get; init; }
    public bool CanRollback { get; init; }
}

public sealed class SnapshotHistoryRowViewModel
{
    public required string TimeText { get; init; }
    public required string ModeText { get; init; }
    public required string DriveName { get; init; }
    public required string UsedText { get; init; }
    public required string FreeText { get; init; }
}

public sealed class MainViewModel : NotifyObject
{
    private int _activeSectionIndex;
    private bool _isBusy;
    private string _busyMessage = string.Empty;
    private double _busyPercent;
    private string _driveTitle = "C: 系统盘";
    private string _freeSpaceText = "--";
    private string _usedSummaryText = "准备扫描...";
    private string _deltaSinceLastText = "首次扫描后可计算真实变化";
    private double _usedPercent;
    private string _systemHealthSummary = string.Empty;
    private bool _hasRebootWarning;
    private string _cleanupBannerText = "默认仅勾选 A 类安全缓存；个人文档、图片与聊天数据库已硬拦截保护。";
    private bool _permanentDeleteDirectly = false;
    private string _selectedTargetDrive = string.Empty;
    private DirectoryRowViewModel? _selectedDirectory;
    private string _aiMetadataPreview = "在左侧选择一个目录后，可点击“预览脱敏元数据”查看将发送给模型的字段（不含任何文件内容）。";
    private string _aiResultHeader = "尚未执行 AI 诊断";
    private string _aiResultRiskBadge = "待诊断";
    private string _aiResultBody = "选择任意高占用目录后点击“AI 深度诊断”，大模型将帮助区分程序内核本体与真缓存，结果仍会经本地安全红线二次核验。";
    private string _aiSafetyGuardNote = string.Empty;
    private string _aiBaseUrl = "https://api.openai.com/v1";
    private string _aiModel = "gpt-4o-mini";
    private bool _aiMaskUserPaths = true;
    private string _aiConfigStatusText = "未测试连接";
    private string _aiConfigStorageHint = string.Empty;

    public int ActiveSectionIndex
    {
        get => _activeSectionIndex;
        set => SetProperty(ref _activeSectionIndex, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set { if (SetProperty(ref _isBusy, value)) Raise(nameof(IsNotBusy)); }
    }

    public bool IsNotBusy => !IsBusy;

    public string BusyMessage
    {
        get => _busyMessage;
        set => SetProperty(ref _busyMessage, value);
    }

    public double BusyPercent
    {
        get => _busyPercent;
        set => SetProperty(ref _busyPercent, value);
    }

    public string DriveTitle { get => _driveTitle; set => SetProperty(ref _driveTitle, value); }
    public string FreeSpaceText { get => _freeSpaceText; set => SetProperty(ref _freeSpaceText, value); }
    public string UsedSummaryText { get => _usedSummaryText; set => SetProperty(ref _usedSummaryText, value); }
    public string DeltaSinceLastText { get => _deltaSinceLastText; set => SetProperty(ref _deltaSinceLastText, value); }
    public double UsedPercent
    {
        get => _usedPercent;
        set { if (SetProperty(ref _usedPercent, value)) Raise(nameof(UsedPercentText)); }
    }
    public string UsedPercentText => $"{UsedPercent:0}%";

    public string SystemHealthSummary { get => _systemHealthSummary; set => SetProperty(ref _systemHealthSummary, value); }
    public bool HasRebootWarning { get => _hasRebootWarning; set => SetProperty(ref _hasRebootWarning, value); }
    public string CleanupBannerText { get => _cleanupBannerText; set => SetProperty(ref _cleanupBannerText, value); }
    public bool PermanentDeleteDirectly { get => _permanentDeleteDirectly; set => SetProperty(ref _permanentDeleteDirectly, value); }
    public string SelectedTargetDrive { get => _selectedTargetDrive; set => SetProperty(ref _selectedTargetDrive, value); }

    public DirectoryRowViewModel? SelectedDirectory
    {
        get => _selectedDirectory;
        set => SetProperty(ref _selectedDirectory, value);
    }

    public string AiMetadataPreview { get => _aiMetadataPreview; set => SetProperty(ref _aiMetadataPreview, value); }
    public string AiResultHeader { get => _aiResultHeader; set => SetProperty(ref _aiResultHeader, value); }
    public string AiResultRiskBadge { get => _aiResultRiskBadge; set => SetProperty(ref _aiResultRiskBadge, value); }
    public string AiResultBody { get => _aiResultBody; set => SetProperty(ref _aiResultBody, value); }
    public string AiSafetyGuardNote { get => _aiSafetyGuardNote; set => SetProperty(ref _aiSafetyGuardNote, value); }

    public string AiBaseUrl { get => _aiBaseUrl; set => SetProperty(ref _aiBaseUrl, value); }
    public string AiModel { get => _aiModel; set => SetProperty(ref _aiModel, value); }
    public bool AiMaskUserPaths { get => _aiMaskUserPaths; set => SetProperty(ref _aiMaskUserPaths, value); }
    public string AiConfigStatusText { get => _aiConfigStatusText; set => SetProperty(ref _aiConfigStatusText, value); }
    public string AiConfigStorageHint { get => _aiConfigStorageHint; set => SetProperty(ref _aiConfigStorageHint, value); }

    public ObservableCollection<ActionSuggestionDto> Suggestions { get; } = [];
    public ObservableCollection<SourceRowViewModel> Sources { get; } = [];
    public ObservableCollection<DirectoryRowViewModel> Directories { get; } = [];
    public ObservableCollection<CleanupRowViewModel> CleanupCandidates { get; } = [];
    public ObservableCollection<MigrationRowViewModel> MigrationCandidates { get; } = [];
    public ObservableCollection<DriveTargetDto> TargetDrives { get; } = [];
    public ObservableCollection<SnapshotHistoryRowViewModel> SnapshotHistory { get; } = [];

    public void RefreshDriveSpaceQuick(IStorageFormatter fmt)
    {
        try
        {
            var sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
            var drive = new DriveInfo(sysRoot);
            if (!drive.IsReady) return;
            var used = drive.TotalSize - drive.AvailableFreeSpace;
            FreeSpaceText = fmt.FormatBytes(drive.AvailableFreeSpace);
            UsedSummaryText = $"已用 {fmt.FormatBytes(used)} / 共 {fmt.FormatBytes(drive.TotalSize)}";
            UsedPercent = drive.TotalSize <= 0 ? 0 : Math.Clamp((double)used / drive.TotalSize * 100.0, 0, 100);
        }
        catch
        {
        }
    }

    public void ApplySnapshot(DashboardSnapshotDto snap, IStorageFormatter fmt)
    {
        DriveTitle = $"{snap.DriveName} 系统盘";
        FreeSpaceText = fmt.FormatBytes(snap.FreeBytes);
        UsedSummaryText = $"已用 {fmt.FormatBytes(snap.UsedBytes)} / 共 {fmt.FormatBytes(snap.TotalBytes)}";
        UsedPercent = snap.TotalBytes <= 0 ? 0 : Math.Clamp((double)snap.UsedBytes / snap.TotalBytes * 100.0, 0, 100);
        SystemHealthSummary = snap.SystemHealth.Summary;
        HasRebootWarning = snap.SystemHealth.IsAnyRebootPending;

        DeltaSinceLastText = snap.DeltaUsedBytesSincePrevious.HasValue && snap.PreviousScanAtUtc.HasValue
            ? $"较上次（{snap.PreviousScanAtUtc.Value.ToLocalTime():MM-dd HH:mm}）已用变化：{fmt.FormatSignedBytes(snap.DeltaUsedBytesSincePrevious.Value)}"
            : "已记录本次基线快照，下次扫描将显示真实增减量";

        Suggestions.Clear();
        foreach (var s in snap.Suggestions) Suggestions.Add(s);

        Sources.Clear();
        var maxSrc = snap.TopSources.Count == 0 ? 1 : Math.Max(1, snap.TopSources.Max(x => x.SizeBytes));
        foreach (var src in snap.TopSources)
        {
            Sources.Add(new SourceRowViewModel
            {
                Name = src.Name,
                Badge = src.Badge,
                SizeText = fmt.FormatBytes(src.SizeBytes),
                DeltaText = src.DeltaBytes.HasValue ? fmt.FormatSignedBytes(src.DeltaBytes.Value) : "基线",
                Description = src.Description,
                PrimaryPath = src.PrimaryPath ?? string.Empty,
                RatioPercent = Math.Clamp((double)src.SizeBytes / maxSrc * 100.0, 4, 100)
            });
        }

        Directories.Clear();
        foreach (var d in snap.TopDirectories)
        {
            var status = d.IsProtected
                ? "受保护"
                : d.IsTruncated
                    ? "快扫截断(可深扫)"
                    : d.RequiresAdmin
                        ? "需管理员"
                        : "可 AI 诊断";

            Directories.Add(new DirectoryRowViewModel
            {
                Raw = d,
                Name = d.Name,
                Category = d.Category,
                FullPath = d.FullPath,
                SizeText = fmt.FormatBytes(d.SizeBytes),
                DeltaText = d.DeltaBytes.HasValue ? fmt.FormatSignedBytes(d.DeltaBytes.Value) : "--",
                StatusText = status,
                Description = d.Description,
                FileCount = d.FileCount
            });
        }

        SelectedDirectory = Directories.FirstOrDefault();

        SnapshotHistory.Clear();
        foreach (var h in snap.RecentSnapshots)
        {
            SnapshotHistory.Add(new SnapshotHistoryRowViewModel
            {
                TimeText = h.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                ModeText = h.ScanMode == "Deep" ? "深度扫描" : "快速扫描",
                DriveName = h.DriveName,
                UsedText = fmt.FormatBytes(h.UsedBytes),
                FreeText = fmt.FormatBytes(h.FreeBytes)
            });
        }
    }

    public void ApplyCleanupCandidates(IReadOnlyList<CleanupCandidateDto> items, IStorageFormatter fmt)
    {
        CleanupCandidates.Clear();
        foreach (var item in items)
        {
            var tierLabel = item.Tier switch
            {
                "A" => "A 类 · 安全缓存",
                "B" => "B 类 · 工具/日志",
                "C" => "C 类 · 系统级",
                _ => "D 类 · 手动"
            };

            CleanupCandidates.Add(new CleanupRowViewModel
            {
                Raw = item,
                IsSelected = item.DefaultSelected && !item.BlockedByRebootPending,
                TierLabel = tierLabel,
                Category = item.Category,
                Name = item.Name,
                FullPath = item.FullPath,
                SizeText = fmt.FormatBytes(item.SizeBytes),
                Description = item.Description,
                WarningNote = item.WarningNote
            });
        }

        UpdateCleanupSelectionSummary(fmt);
    }

    public void UpdateCleanupSelectionSummary(IStorageFormatter fmt)
    {
        var selected = CleanupCandidates.Where(c => c.IsSelected).ToList();
        var bytes = selected.Sum(c => c.Raw.SizeBytes);
        CleanupBannerText = selected.Count == 0
            ? $"共发现 {CleanupCandidates.Count} 个候选清理项，当前未勾选任何项。"
            : $"已勾选 {selected.Count}/{CleanupCandidates.Count} 项，预计可处理 {fmt.FormatBytes(bytes)}（执行后将以实测空间差值为准）。";
    }

    public void ApplyMigrationPlan(MigrationPlanDto plan, IStorageFormatter fmt)
    {
        TargetDrives.Clear();
        foreach (var d in plan.AvailableTargetDrives) TargetDrives.Add(d);
        SelectedTargetDrive = plan.SelectedTargetDrive;

        MigrationCandidates.Clear();
        foreach (var c in plan.Candidates)
        {
            var statusLabel = c.Status switch
            {
                "Protected" => "受保护（禁止迁移）",
                "Copied" => "已复制校验（可切换联接）",
                "Switched" => "已切换联接（可回滚）",
                "RollbackAvailable" => "可回滚",
                "Failed" => "上次失败（请重试）",
                _ => "待复制"
            };

            var canCopy = !c.IsProtected && !c.IsAlreadyJunction && c.Status is "Ready" or "Failed" or "RolledBack";
            var canSwitch = !c.IsProtected && !c.IsAlreadyJunction && c.Status == "Copied";
            var canRollback = c.HasBackup;

            MigrationCandidates.Add(new MigrationRowViewModel
            {
                Raw = c,
                AppName = c.AppName,
                DisplayName = c.DisplayName,
                SourcePath = c.SourcePath,
                TargetPath = c.SuggestedTargetPath,
                SizeText = c.IsAlreadyJunction ? "已联接" : fmt.FormatBytes(c.SizeBytes),
                StatusLabel = statusLabel,
                ProcessStatusText = c.IsAppRunning ? $"{c.AppName} 运行中（需先退出）" : $"{c.AppName} 未运行",
                Reason = c.Reason,
                CanCopy = canCopy,
                CanSwitch = canSwitch,
                CanRollback = canRollback
            });
        }
    }
}
