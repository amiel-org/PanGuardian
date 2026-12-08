using PanGuardian.Adapters.Helpers;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;

namespace PanGuardian.Application.Services;

public sealed class MigrationPlannerService : IMigrationPlanner
{
    private readonly ISystemPlatformService _platformService;
    private readonly IMigrationStateRepository _stateRepo;

    public MigrationPlannerService(ISystemPlatformService platformService, IMigrationStateRepository stateRepo)
    {
        _platformService = platformService;
        _stateRepo = stateRepo;
    }

    public MigrationPlanDto BuildPlan(string? preferredTargetDriveRoot = null)
    {
        var drives = _platformService.GetAvailableTargetDrives()
            .Where(d => !d.IsSystemDrive)
            .ToList();

        var selectedDrive = !string.IsNullOrWhiteSpace(preferredTargetDriveRoot) &&
                            drives.Any(d => d.RootPath.Equals(preferredTargetDriveRoot, StringComparison.OrdinalIgnoreCase))
            ? preferredTargetDriveRoot
            : drives.FirstOrDefault(d => d.IsNtfs)?.RootPath ?? drives.FirstOrDefault()?.RootPath ?? string.Empty;

        var candidates = new List<MigrationCandidateDto>();
        if (string.IsNullOrWhiteSpace(selectedDrive))
        {
            return new MigrationPlanDto
            {
                SelectedTargetDrive = string.Empty,
                AvailableTargetDrives = drives,
                Candidates = candidates
            };
        }

        var states = _stateRepo.GetAllLatestStates();
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var appDataRoaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var appDataLocal = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var weChatClosed = _platformService.IsApplicationClosed("微信");
        var weComClosed = _platformService.IsApplicationClosed("企业微信");

        DiscoverWeChat3Candidates(candidates, states, Path.Combine(documents, "WeChat Files"), selectedDrive, !weChatClosed);
        DiscoverWeChat4Candidates(candidates, states, Path.Combine(documents, "xwechat_files"), selectedDrive, !weChatClosed);

        AddCandidateIfExists(candidates, states, "微信", "微信本地缓存 (AppData\\Local)",
            Path.Combine(appDataLocal, "Tencent", "WeChat"),
            Path.Combine(selectedDrive, "PanGuardianData", "WeChat", "LocalCache"),
            isProtected: false, isAppRunning: !weChatClosed,
            "本地缓存与临时数据，可安全迁移。");

        AddCandidateIfExists(candidates, states, "微信", "微信配置与漫游目录 (受保护)",
            Path.Combine(appDataRoaming, "Tencent", "WeChat"),
            Path.Combine(selectedDrive, "PanGuardianData", "WeChat", "Roaming"),
            isProtected: true, isAppRunning: !weChatClosed,
            "包含配置与登录状态，默认受保护禁止自动迁移。");

        AddCandidateIfExists(candidates, states, "企业微信", "企业微信本地缓存 (AppData\\Local)",
            Path.Combine(appDataLocal, "Tencent", "WXWork"),
            Path.Combine(selectedDrive, "PanGuardianData", "WeCom", "LocalCache"),
            isProtected: false, isAppRunning: !weComClosed,
            "本地缓存与临时数据，优先迁移。");

        AddCandidateIfExists(candidates, states, "企业微信", "企业微信工作数据 (AppData\\Roaming)",
            Path.Combine(appDataRoaming, "Tencent", "WXWork"),
            Path.Combine(selectedDrive, "PanGuardianData", "WeCom", "Roaming"),
            isProtected: false, isAppRunning: !weComClosed,
            "包含工作附件与缓存，退出企业微信后可迁移并支持一键回滚。");

        AddCandidateIfExists(candidates, states, "企业微信", "企业微信文档目录 (受保护)",
            Path.Combine(documents, "WXWork"),
            Path.Combine(selectedDrive, "PanGuardianData", "WeCom", "Documents"),
            isProtected: true, isAppRunning: !weComClosed,
            "混有个人业务文档与聊天数据库，默认受保护禁止自动迁移。");

        return new MigrationPlanDto
        {
            SelectedTargetDrive = selectedDrive,
            AvailableTargetDrives = drives,
            Candidates = candidates
                .OrderBy(c => c.IsProtected)
                .ThenByDescending(c => c.SizeBytes)
                .ToList()
        };
    }

    private static void DiscoverWeChat3Candidates(
        List<MigrationCandidateDto> candidates,
        IReadOnlyDictionary<string, MigrationStateRecordDto> states,
        string weChatFilesRoot,
        string targetDrive,
        bool isAppRunning)
    {
        if (!Directory.Exists(weChatFilesRoot)) return;

        try
        {
            foreach (var accountDir in Directory.EnumerateDirectories(weChatFilesRoot))
            {
                var accountName = Path.GetFileName(accountDir);
                if (accountName.Equals("All Users", StringComparison.OrdinalIgnoreCase) ||
                    accountName.Equals("Applet", StringComparison.OrdinalIgnoreCase) ||
                    accountName.Equals("WMPF", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var fileStorage = Path.Combine(accountDir, "FileStorage");
                AddCandidateIfExists(candidates, states, "微信", $"微信媒体与附件 ({accountName}\\FileStorage)",
                    fileStorage,
                    Path.Combine(targetDrive, "PanGuardianData", "WeChat", accountName, "FileStorage"),
                    isProtected: false, isAppRunning: isAppRunning,
                    "仅迁移图片、视频与文件附件，绝不触碰聊天记录数据库(Msg)。");

                var msgDb = Path.Combine(accountDir, "Msg");
                AddCandidateIfExists(candidates, states, "微信", $"微信聊天数据库 ({accountName}\\Msg · 受保护)",
                    msgDb,
                    Path.Combine(targetDrive, "PanGuardianData", "WeChat", accountName, "Msg"),
                    isProtected: true, isAppRunning: isAppRunning,
                    "聊天记录核心数据库，严格保护，禁止迁移或删除。");
            }
        }
        catch
        {
        }
    }

    private static void DiscoverWeChat4Candidates(
        List<MigrationCandidateDto> candidates,
        IReadOnlyDictionary<string, MigrationStateRecordDto> states,
        string xWeChatRoot,
        string targetDrive,
        bool isAppRunning)
    {
        if (!Directory.Exists(xWeChatRoot)) return;

        try
        {
            foreach (var accountDir in Directory.EnumerateDirectories(xWeChatRoot))
            {
                var accountName = Path.GetFileName(accountDir);
                var attachDir = Path.Combine(accountDir, "msg", "attach");
                AddCandidateIfExists(candidates, states, "微信", $"微信 4.x 媒体附件 ({accountName}\\attach)",
                    attachDir,
                    Path.Combine(targetDrive, "PanGuardianData", "WeChat4", accountName, "attach"),
                    isProtected: false, isAppRunning: isAppRunning,
                    "微信 4.x 图片/视频/文件附件目录，不触碰 db_storage 聊天数据库。");

                var dbStorage = Path.Combine(accountDir, "db_storage");
                AddCandidateIfExists(candidates, states, "微信", $"微信 4.x 聊天数据库 ({accountName}\\db_storage · 受保护)",
                    dbStorage,
                    Path.Combine(targetDrive, "PanGuardianData", "WeChat4", accountName, "db_storage"),
                    isProtected: true, isAppRunning: isAppRunning,
                    "微信 4.x 聊天核心数据库，严格保护，禁止自动迁移。");
            }
        }
        catch
        {
        }
    }

    private static void AddCandidateIfExists(
        List<MigrationCandidateDto> candidates,
        IReadOnlyDictionary<string, MigrationStateRecordDto> states,
        string appName,
        string displayName,
        string sourcePath,
        string targetPath,
        bool isProtected,
        bool isAppRunning,
        string reason)
    {
        if (!Directory.Exists(sourcePath)) return;

        var isJunction = DirectoryMeasureHelper.IsReparsePoint(sourcePath);
        var backupPath = sourcePath + ".pangd.backup";
        var hasBackup = Directory.Exists(backupPath);
        var sizeBytes = isJunction ? 0 : DirectoryMeasureHelper.Measure(sourcePath).TotalBytes;

        var status = "Ready";
        if (isProtected) status = "Protected";
        else if (isJunction && hasBackup) status = "Switched";
        else if (states.TryGetValue(sourcePath, out var saved)) status = saved.State;
        else if (hasBackup) status = "RollbackAvailable";

        candidates.Add(new MigrationCandidateDto
        {
            AppName = appName,
            DisplayName = displayName,
            SourcePath = sourcePath,
            SuggestedTargetPath = targetPath,
            SizeBytes = sizeBytes,
            IsProtected = isProtected,
            IsAlreadyJunction = isJunction,
            HasBackup = hasBackup,
            IsAppRunning = isAppRunning,
            Status = status,
            Reason = reason
        });
    }
}
