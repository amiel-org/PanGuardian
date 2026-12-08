namespace PanGuardian.Contracts.Dtos;

public sealed record DriveTargetDto
{
    public required string RootPath { get; init; }
    public required string Label { get; init; }
    public required string DriveFormat { get; init; }
    public long TotalBytes { get; init; }
    public long AvailableFreeBytes { get; init; }
    public bool IsSystemDrive { get; init; }
    public bool IsNtfs => string.Equals(DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
}

public sealed record SystemHealthStatusDto
{
    public bool IsAdministrator { get; init; }
    public bool WindowsUpdateRebootPending { get; init; }
    public bool CbsRebootPending { get; init; }
    public bool CbsLogRecentlyActive { get; init; }
    public bool IsAnyRebootPending => WindowsUpdateRebootPending || CbsRebootPending;
    public string Summary { get; init; } = string.Empty;
}

public sealed record ScanProgressDto
{
    public required string Stage { get; init; }
    public string CurrentPath { get; init; } = string.Empty;
    public int CompletedSteps { get; init; }
    public int TotalSteps { get; init; }
    public double Percent => TotalSteps <= 0 ? 0 : Math.Clamp((double)CompletedSteps / TotalSteps * 100.0, 0, 100);
}

public sealed record DirectoryNodeDto
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public string Category { get; init; } = "未分类";
    public string RiskLevel { get; init; } = "Review";
    public string RecommendedAction { get; init; } = "Review";
    public string Description { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public long? DeltaBytes { get; init; }
    public long FileCount { get; init; }
    public int AccessDeniedCount { get; init; }
    public bool RequiresAdmin { get; init; }
    public bool IsTruncated { get; init; }
    public bool IsProtected { get; init; }
    public DateTime? LastModifiedUtc { get; init; }
}

public sealed record SourceUsageDto
{
    public required string Name { get; init; }
    public required string Badge { get; init; }
    public string RiskLevel { get; init; } = "Safe";
    public long SizeBytes { get; init; }
    public long? DeltaBytes { get; init; }
    public string? PrimaryPath { get; init; }
    public int AccessDeniedCount { get; init; }
    public bool RequiresAdmin { get; init; }
    public string Description { get; init; } = string.Empty;
}

public sealed record LargeFileDto
{
    public required string FileName { get; init; }
    public required string FullPath { get; init; }
    public required string Category { get; init; }
    public long SizeBytes { get; init; }
    public DateTime LastModifiedAtUtc { get; init; }
}

public sealed record ActionSuggestionDto
{
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public required string PrimaryActionLabel { get; init; }
    public required string TargetSection { get; init; }
    public string Severity { get; init; } = "Info";
}

public sealed record ScanSnapshotSummaryDto
{
    public long Id { get; init; }
    public required string ScanMode { get; init; }
    public required string DriveName { get; init; }
    public long TotalBytes { get; init; }
    public long UsedBytes { get; init; }
    public long FreeBytes { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

public sealed record DashboardSnapshotDto
{
    public long SnapshotId { get; init; }
    public DateTime ScannedAtUtc { get; init; }
    public string ScanMode { get; init; } = "Quick";
    public required string DriveName { get; init; }
    public long TotalBytes { get; init; }
    public long UsedBytes { get; init; }
    public long FreeBytes { get; init; }
    public long? DeltaUsedBytesSincePrevious { get; init; }
    public DateTime? PreviousScanAtUtc { get; init; }
    public SystemHealthStatusDto SystemHealth { get; init; } = new();
    public IReadOnlyList<SourceUsageDto> TopSources { get; init; } = [];
    public IReadOnlyList<DirectoryNodeDto> TopDirectories { get; init; } = [];
    public IReadOnlyList<LargeFileDto> LargeFiles { get; init; } = [];
    public IReadOnlyList<ActionSuggestionDto> Suggestions { get; init; } = [];
    public IReadOnlyList<ScanSnapshotSummaryDto> RecentSnapshots { get; init; } = [];
}
