using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Enums;

namespace PanGuardian.Domain.Interfaces;

public interface IStorageFormatter
{
    string FormatBytes(long bytes);
    string FormatSignedBytes(long bytes);
}

public interface ISourceAdapter
{
    string SourceName { get; }
    string Badge { get; }
    int Priority { get; }
    IReadOnlyList<CleanupCandidateDto> DiscoverCleanupCandidates(SystemHealthStatusDto health, CancellationToken cancellationToken = default);
    SourceUsageDto ScanUsage(CancellationToken cancellationToken = default);
}

public interface IScannerService
{
    Task<DashboardSnapshotDto> ScanAsync(
        ScanMode mode = ScanMode.Quick,
        IProgress<ScanProgressDto>? progress = null,
        CancellationToken cancellationToken = default);
}

public interface ISafetyGuard
{
    SafetyCheckResultDto EvaluateDeleteTarget(string fullPath, bool isDirectory, bool clearContentsOnly, SystemHealthStatusDto health);
    SafetyCheckResultDto EvaluateArchiveTarget(string sourcePath, string archiveRoot);
    AiDiagnosisResultDto EnforceOnAiDiagnosis(AiDiagnosisResultDto rawDiagnosis, DirectoryMetadataSummaryDto metadata, SystemHealthStatusDto health);
    bool IsProtectedPath(string fullPath);
}

public interface ICleanupService
{
    Task<IReadOnlyList<CleanupCandidateDto>> ScanCandidatesAsync(CancellationToken cancellationToken = default);
    Task<CleanupExecutionResultDto> ExecuteCleanupAsync(
        IEnumerable<CleanupCandidateDto> selectedCandidates,
        bool permanentDeleteDirectly,
        IProgress<ScanProgressDto>? progress = null,
        CancellationToken cancellationToken = default);
    Task<CleanupExecutionResultDto> ArchiveFolderOldFilesAsync(
        string folderLabel,
        string sourceFolder,
        string targetDriveRoot,
        int minAgeDays,
        long minSizeBytes,
        CancellationToken cancellationToken = default);
}

public interface ISystemPlatformService
{
    SystemHealthStatusDto GetSystemHealth();
    IReadOnlyList<DriveTargetDto> GetAvailableTargetDrives();
    string GetPreferredTargetDriveRoot();
    bool IsApplicationClosed(string appName);
    IReadOnlyList<string> GetRunningProcessNames();
    long GetDriveAvailableFreeBytes(string path);
    void MoveToRecycleBin(string path, bool isDirectory);
    void DeletePermanently(string path, bool isDirectory);
    void CreateDirectoryJunction(string linkPath, string targetPath);
    (bool Success, string Message) RunElevatedDismComponentCleanup();
}

public interface ISnapshotRepository
{
    long SaveSnapshot(DashboardSnapshotDto snapshot);
    DashboardSnapshotDto? GetLatestSnapshot();
    IReadOnlyList<ScanSnapshotSummaryDto> GetRecentSnapshots(int limit = 15);
    IReadOnlyDictionary<string, long> GetPreviousDirectorySizes(long? excludeSnapshotId = null);
    IReadOnlyDictionary<string, long> GetPreviousSourceSizes(long? excludeSnapshotId = null);
    void RecordCleanupAudit(string actionName, string targetPath, long beforeBytes, long afterBytes, bool success, string message);
}

public interface IMigrationStateRepository
{
    void UpsertState(MigrationStateRecordDto record);
    IReadOnlyDictionary<string, MigrationStateRecordDto> GetAllLatestStates();
}

public interface IMigrationPlanner
{
    MigrationPlanDto BuildPlan(string? preferredTargetDriveRoot = null);
}

public interface IMigrationPrechecker
{
    MigrationPrecheckResultDto Check(MigrationCandidateDto candidate);
}

public interface IMigrationExecutor
{
    MigrationExecutionResultDto ExecuteCopy(MigrationCandidateDto candidate, CancellationToken cancellationToken = default);
}

public interface IMigrationSwitcher
{
    MigrationSwitchResultDto SwitchToJunction(MigrationCandidateDto candidate);
}

public interface IMigrationRollbackExecutor
{
    MigrationRollbackResultDto Restore(MigrationCandidateDto candidate);
}

public interface IAiConfigStore
{
    AiConfigDto Load();
    void Save(AiConfigDto config);
    string GetStoragePath();
}

public interface IAiAdvisorService
{
    DirectoryMetadataSummaryDto CollectMetadata(string directoryPath, bool maskUserPaths = true, CancellationToken cancellationToken = default);
    string BuildPromptPreview(DirectoryMetadataSummaryDto metadata);
    Task<AiConnectionTestResultDto> TestConnectionAsync(AiConfigDto config, CancellationToken cancellationToken = default);
    Task<AiDiagnosisResultDto> DiagnoseDirectoryAsync(string directoryPath, AiConfigDto config, CancellationToken cancellationToken = default);
    string BuildDrivePromptPreview(DashboardSnapshotDto snapshot, IReadOnlyList<CleanupCandidateDto> candidates, bool maskUserPaths = true);
    Task<AiDriveDiagnosisDto> DiagnoseDriveAsync(
        DashboardSnapshotDto snapshot,
        IReadOnlyList<CleanupCandidateDto> candidates,
        AiConfigDto config,
        CancellationToken cancellationToken = default);
}
