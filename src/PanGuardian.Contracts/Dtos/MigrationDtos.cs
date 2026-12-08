namespace PanGuardian.Contracts.Dtos;

public sealed record MigrationCandidateDto
{
    public required string AppName { get; init; }
    public required string DisplayName { get; init; }
    public required string SourcePath { get; init; }
    public required string SuggestedTargetPath { get; init; }
    public long SizeBytes { get; init; }
    public bool IsProtected { get; init; }
    public bool IsAlreadyJunction { get; init; }
    public bool HasBackup { get; init; }
    public bool IsAppRunning { get; init; }
    public string Status { get; init; } = "Ready";
    public string Reason { get; init; } = string.Empty;
}

public sealed record MigrationPlanDto
{
    public string SelectedTargetDrive { get; init; } = string.Empty;
    public IReadOnlyList<DriveTargetDto> AvailableTargetDrives { get; init; } = [];
    public IReadOnlyList<MigrationCandidateDto> Candidates { get; init; } = [];
}

public sealed record MigrationPrecheckResultDto
{
    public required string SourcePath { get; init; }
    public required string TargetPath { get; init; }
    public bool CanProceed { get; init; }
    public bool TargetIsNtfs { get; init; }
    public bool HasEnoughSpace { get; init; }
    public bool TargetIsEmptyOrMissing { get; init; }
    public bool IsAppClosed { get; init; }
    public long RequiredBytes { get; init; }
    public long RequiredWithBufferBytes { get; init; }
    public long AvailableBytes { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed record MigrationExecutionResultDto
{
    public required string SourcePath { get; init; }
    public required string TargetPath { get; init; }
    public bool Success { get; init; }
    public long SourceFileCount { get; init; }
    public long TargetFileCount { get; init; }
    public long SourceBytes { get; init; }
    public long TargetBytes { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed record MigrationSwitchResultDto
{
    public required string SourcePath { get; init; }
    public required string TargetPath { get; init; }
    public required string BackupPath { get; init; }
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed record MigrationRollbackResultDto
{
    public required string SourcePath { get; init; }
    public required string BackupPath { get; init; }
    public bool Success { get; init; }
    public string Message { get; init; } = string.Empty;
}

public sealed record MigrationStateRecordDto
{
    public required string AppName { get; init; }
    public required string DisplayName { get; init; }
    public required string SourcePath { get; init; }
    public required string TargetPath { get; init; }
    public string BackupPath { get; init; } = string.Empty;
    public required string State { get; init; }
    public bool Success { get; init; }
    public long SourceFileCount { get; init; }
    public long TargetFileCount { get; init; }
    public long SourceBytes { get; init; }
    public long TargetBytes { get; init; }
    public string Message { get; init; } = string.Empty;
    public DateTime UpdatedAtUtc { get; init; }
}
