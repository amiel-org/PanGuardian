using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Enums;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Orchestrators;

public sealed class DashboardOrchestrator
{
    public IScannerService Scanner { get; }
    public ICleanupService Cleanup { get; }
    public IMigrationPlanner MigrationPlanner { get; }
    public IMigrationExecutor MigrationExecutor { get; }
    public IMigrationSwitcher MigrationSwitcher { get; }
    public IMigrationRollbackExecutor MigrationRollback { get; }
    public IAiConfigStore AiConfigStore { get; }
    public IAiAdvisorService AiAdvisor { get; }
    public ISystemPlatformService Platform { get; }
    public IStorageFormatter Formatter { get; }

    public DashboardOrchestrator(
        IScannerService scanner,
        ICleanupService cleanup,
        IMigrationPlanner migrationPlanner,
        IMigrationExecutor migrationExecutor,
        IMigrationSwitcher migrationSwitcher,
        IMigrationRollbackExecutor migrationRollback,
        IAiConfigStore aiConfigStore,
        IAiAdvisorService aiAdvisor,
        ISystemPlatformService platform,
        IStorageFormatter formatter)
    {
        Scanner = scanner;
        Cleanup = cleanup;
        MigrationPlanner = migrationPlanner;
        MigrationExecutor = migrationExecutor;
        MigrationSwitcher = migrationSwitcher;
        MigrationRollback = migrationRollback;
        AiConfigStore = aiConfigStore;
        AiAdvisor = aiAdvisor;
        Platform = platform;
        Formatter = formatter;
    }

    public Task<DashboardSnapshotDto> ScanAsync(
        ScanMode mode = ScanMode.Quick,
        IProgress<ScanProgressDto>? progress = null,
        CancellationToken cancellationToken = default)
        => Scanner.ScanAsync(mode, progress, cancellationToken);
}
