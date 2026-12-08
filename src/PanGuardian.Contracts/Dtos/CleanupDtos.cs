namespace PanGuardian.Contracts.Dtos;

public sealed record CleanupCandidateDto
{
    public required string Id { get; init; }
    public required string Category { get; init; }
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public string Tier { get; init; } = "A"; // A: 安全缓存, B: 开发/AI缓存, C: 系统级(需管理员), D: 手动归档
    public string RiskLevel { get; init; } = "Safe";
    public bool IsDirectory { get; init; } = true;
    public bool ClearContentsOnly { get; init; } = true;
    public bool DefaultSelected { get; init; }
    public bool RequiresAdmin { get; init; }
    public bool BlockedByRebootPending { get; init; }
    public bool IsArchiveOnly { get; init; }
    public bool IsDismAction { get; init; }
    public long SizeBytes { get; init; }
    public long FileCount { get; init; }
    public DateTime? LastModifiedUtc { get; init; }
    public string Description { get; init; } = string.Empty;
    public string WarningNote { get; init; } = string.Empty;
}

public sealed record CleanupItemOutcomeDto
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public bool Success { get; init; }
    public bool BlockedBySafetyGuard { get; init; }
    public long SizeBeforeBytes { get; init; }
    public long SizeAfterBytes { get; init; }
    public long VerifiedReleasedBytes => Math.Max(0, SizeBeforeBytes - SizeAfterBytes);
    public string Message { get; init; } = string.Empty;
}

public sealed record CleanupExecutionResultDto
{
    public bool Success { get; init; }
    public bool EmptiedRecycleBin { get; init; }
    public long DriveFreeBeforeBytes { get; init; }
    public long DriveFreeAfterBytes { get; init; }
    public long DriveNetReleasedBytes => DriveFreeAfterBytes - DriveFreeBeforeBytes;
    public long TargetVerifiedReleasedBytes { get; init; }
    public int SucceededCount { get; init; }
    public int FailedCount { get; init; }
    public int BlockedCount { get; init; }
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyList<CleanupItemOutcomeDto> Outcomes { get; init; } = [];
}

public sealed record SafetyCheckResultDto
{
    public bool IsAllowed { get; init; }
    public string EffectiveRiskLevel { get; init; } = "Safe";
    public string Reason { get; init; } = string.Empty;
}
