using System.Net;
using System.Text;
using System.Text.Json;
using PanGuardian.Adapters.Sources;
using PanGuardian.Application.Services;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Interfaces;
using PanGuardian.Infrastructure.Ai;
using PanGuardian.Infrastructure.Persistence;
using Xunit;

namespace PanGuardian.Tests;

public sealed class PanGuardianCoreTests : IDisposable
{
    private readonly string _tempRoot;

    public PanGuardianCoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "PanGuardianTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void SafetyGuard_Blocks_WeChatMsgDb_And_BrowserCookies_And_RebootPendingWu()
    {
        var guard = new SafetyGuard();
        var normalHealth = new SystemHealthStatusDto { WindowsUpdateRebootPending = false };
        var rebootHealth = new SystemHealthStatusDto { WindowsUpdateRebootPending = true };

        Assert.True(guard.IsProtectedPath(@"C:\Users\alice\Documents\WeChat Files\wxid_123\Msg"));
        Assert.True(guard.IsProtectedPath(@"C:\Users\alice\Documents\xwechat_files\wxid_123\db_storage"));
        Assert.True(guard.IsProtectedPath(@"C:\Users\alice\AppData\Local\Google\Chrome\User Data\Default\Network"));
        Assert.True(guard.IsProtectedPath(@"C:\Users\alice\AppData\Local\Google\Chrome\User Data\Default\Local Storage"));

        var wuCheck = guard.EvaluateDeleteTarget(@"C:\Windows\SoftwareDistribution\Download", true, true, rebootHealth);
        Assert.False(wuCheck.IsAllowed);
        Assert.Contains("RebootPending", wuCheck.Reason);

        var wuNormal = guard.EvaluateDeleteTarget(@"C:\Windows\SoftwareDistribution\Download", true, true, normalHealth);
        Assert.True(wuNormal.IsAllowed);
    }

    [Fact]
    public void SafetyGuard_Blocks_DirectoryContainingExeOrDll_AsCache()
    {
        var guard = new SafetyGuard();
        var kernelDir = Path.Combine(_tempRoot, "DotNetBrowser", "2.27.0");
        Directory.CreateDirectory(Path.Combine(kernelDir, "chromium"));
        File.WriteAllBytes(Path.Combine(kernelDir, "chromium", "chrome.dll"), new byte[1024]);

        var res = guard.EvaluateDeleteTarget(kernelDir, isDirectory: true, clearContentsOnly: true, new SystemHealthStatusDto());
        Assert.False(res.IsAllowed);
        Assert.Contains(".dll", res.Reason);

        var cacheDir = Path.Combine(kernelDir, "Cache");
        Directory.CreateDirectory(cacheDir);
        File.WriteAllBytes(Path.Combine(cacheDir, "f_0001"), new byte[512]);
        var cacheRes = guard.EvaluateDeleteTarget(cacheDir, isDirectory: true, clearContentsOnly: true, new SystemHealthStatusDto());
        Assert.True(cacheRes.IsAllowed);
    }

    [Fact]
    public void SqliteRepositories_PersistSnapshots_AndComputeRealDeltas()
    {
        var dbPath = Path.Combine(_tempRoot, "test.db");
        var db = new SqliteDatabase(dbPath);
        var snapRepo = new SqliteSnapshotRepository(db);
        var migRepo = new SqliteMigrationStateRepository(db);

        var s1 = new DashboardSnapshotDto
        {
            DriveName = "C:",
            ScanMode = "Quick",
            ScannedAtUtc = DateTime.UtcNow.AddDays(-1),
            TotalBytes = 500_000_000_000,
            UsedBytes = 300_000_000_000,
            FreeBytes = 200_000_000_000,
            TopSources = [new SourceUsageDto { Name = "开发与 AI 工具缓存", Badge = "可清理", SizeBytes = 1_000_000_000 }],
            TopDirectories = [new DirectoryNodeDto { Name = "uv", FullPath = @"C:\Users\u\AppData\Local\uv", SizeBytes = 500_000_000 }]
        };

        var id1 = snapRepo.SaveSnapshot(s1);
        Assert.True(id1 > 0);

        var prevSources = snapRepo.GetPreviousSourceSizes();
        var prevDirs = snapRepo.GetPreviousDirectorySizes();
        Assert.Equal(1_000_000_000, prevSources["开发与 AI 工具缓存"]);
        Assert.Equal(500_000_000, prevDirs[@"C:\Users\u\AppData\Local\uv"]);

        migRepo.UpsertState(new MigrationStateRecordDto
        {
            AppName = "微信",
            DisplayName = "FileStorage",
            SourcePath = @"C:\src",
            TargetPath = @"D:\dst",
            BackupPath = @"C:\src.pangd.backup",
            State = "Copied",
            Success = true,
            SourceFileCount = 10,
            TargetFileCount = 10,
            SourceBytes = 2048,
            TargetBytes = 2048,
            Message = "OK",
            UpdatedAtUtc = DateTime.UtcNow
        });

        var states = migRepo.GetAllLatestStates();
        Assert.Equal("Copied", states[@"C:\src"].State);
    }

    [Fact]
    public async Task CleanupService_VerifiesRealBeforeAfterBytes_AndArchivesOldFilesSafely()
    {
        var db = new SqliteDatabase(Path.Combine(_tempRoot, "cleanup.db"));
        var snapRepo = new SqliteSnapshotRepository(db);
        var platform = new FakePlatformService { AppClosed = true };
        var guard = new SafetyGuard();
        var formatter = new ByteSizeFormatter();
        var svc = new CleanupService([], guard, platform, snapRepo, formatter);

        var cacheDir = Path.Combine(_tempRoot, "npm-cache");
        Directory.CreateDirectory(cacheDir);
        File.WriteAllBytes(Path.Combine(cacheDir, "pkg1.tgz"), new byte[4096]);
        File.WriteAllBytes(Path.Combine(cacheDir, "pkg2.tgz"), new byte[2048]);

        var candidate = new CleanupCandidateDto
        {
            Id = "test-npm",
            Category = "包管理器缓存",
            Name = "npm-cache",
            FullPath = cacheDir,
            IsDirectory = true,
            ClearContentsOnly = true,
            SizeBytes = 6144
        };

        var execRes = await svc.ExecuteCleanupAsync([candidate], permanentDeleteDirectly: true);
        Assert.True(execRes.Success);
        Assert.Equal(6144, execRes.TargetVerifiedReleasedBytes);
        Assert.True(Directory.Exists(cacheDir));
        Assert.Empty(Directory.EnumerateFileSystemEntries(cacheDir));

        var desktopDir = Path.Combine(_tempRoot, "FakeDesktop");
        var targetDrive = Path.Combine(_tempRoot, "FakeD");
        Directory.CreateDirectory(desktopDir);
        Directory.CreateDirectory(targetDrive);

        var oldFile = Path.Combine(desktopDir, "old_video.mp4");
        var newFile = Path.Combine(desktopDir, "new_doc.txt");
        File.WriteAllBytes(oldFile, new byte[8192]);
        File.SetLastWriteTimeUtc(oldFile, DateTime.UtcNow.AddDays(-120));
        File.WriteAllBytes(newFile, new byte[1024]);

        var archiveRes = await svc.ArchiveFolderOldFilesAsync("桌面", desktopDir, targetDrive, minAgeDays: 90, minSizeBytes: 1024);
        Assert.True(archiveRes.Success);
        Assert.Equal(1, archiveRes.SucceededCount);
        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(newFile));
    }

    [Fact]
    public void MigrationPipeline_EnforcesAppClosed_AndCompletesCopySwitchRollback()
    {
        var db = new SqliteDatabase(Path.Combine(_tempRoot, "mig.db"));
        var stateRepo = new SqliteMigrationStateRepository(db);
        var platform = new FakePlatformService { AppClosed = true };
        var formatter = new ByteSizeFormatter();

        var prechecker = new MigrationPrecheckService(platform, formatter);
        var executor = new MigrationExecutorService(prechecker, stateRepo);
        var switcher = new MigrationSwitchService(platform, stateRepo);
        var rollback = new MigrationRollbackExecutorService(platform, stateRepo);

        var src = Path.Combine(_tempRoot, "WeChat_FileStorage");
        var dst = Path.Combine(_tempRoot, "TargetD", "FileStorage");
        Directory.CreateDirectory(Path.Combine(src, "Image"));
        File.WriteAllBytes(Path.Combine(src, "Image", "a.jpg"), new byte[1024]);
        File.WriteAllBytes(Path.Combine(src, "Image", "b.jpg"), new byte[2048]);

        var candidate = new MigrationCandidateDto
        {
            AppName = "微信",
            DisplayName = "微信媒体附件",
            SourcePath = src,
            SuggestedTargetPath = dst,
            SizeBytes = 3072,
            IsProtected = false
        };

        var copyRes = executor.ExecuteCopy(candidate);
        Assert.True(copyRes.Success, copyRes.Message);
        Assert.Equal(2, copyRes.TargetFileCount);
        Assert.Equal(3072, copyRes.TargetBytes);

        platform.AppClosed = false;
        var blockedSwitch = switcher.SwitchToJunction(candidate);
        Assert.False(blockedSwitch.Success);
        Assert.Contains("仍在运行", blockedSwitch.Message);

        platform.AppClosed = true;
        var switchRes = switcher.SwitchToJunction(candidate);
        Assert.True(switchRes.Success, switchRes.Message);
        Assert.True(Directory.Exists(src + ".pangd.backup"));

        platform.AppClosed = false;
        var blockedRollback = rollback.Restore(candidate);
        Assert.False(blockedRollback.Success);

        platform.AppClosed = true;
        var rollbackRes = rollback.Restore(candidate);
        Assert.True(rollbackRes.Success, rollbackRes.Message);
        Assert.False(Directory.Exists(src + ".pangd.backup"));
        Assert.True(File.Exists(Path.Combine(src, "Image", "a.jpg")));
    }

    [Fact]
    public async Task AiAdvisor_MasksPaths_AndSafetyGuardOverridesUnsafeAiVerdict()
    {
        var cfgPath = Path.Combine(_tempRoot, "ai-config.json");
        var store = new DpapiAiConfigStore(cfgPath);
        store.Save(new AiConfigDto { BaseUrl = "https://api.example.com/v1", Model = "gpt-4o-mini", ApiKey = "sk-test-123456" });
        var loaded = store.Load();
        Assert.Equal("sk-test-123456", loaded.ApiKey);
        Assert.DoesNotContain("sk-test-123456", File.ReadAllText(cfgPath));

        Assert.Equal("https://api.openai.com/v1/chat/completions", OpenAiCompatibleAdvisorService.ResolveChatCompletionsEndpoint("https://api.openai.com/v1/"));
        Assert.Equal(@"C:\Users\<USER>\AppData\Roaming\iSlide", OpenAiCompatibleAdvisorService.MaskPath(@"C:\Users\liang\AppData\Roaming\iSlide"));

        var mixedDir = Path.Combine(_tempRoot, "DotNetBrowser");
        Directory.CreateDirectory(Path.Combine(mixedDir, "chromium"));
        Directory.CreateDirectory(Path.Combine(mixedDir, "Cache"));
        File.WriteAllBytes(Path.Combine(mixedDir, "chromium", "chrome.dll"), new byte[4096]);
        File.WriteAllBytes(Path.Combine(mixedDir, "Cache", "data_0"), new byte[1024]);

        var fakeAiJson = JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new
                {
                    message = new
                    {
                        content = """{"classification":"浏览器缓存","risk_level":"Safe","summary":"看起来像缓存","recommended_action":"可以直接全删","safe_to_clean_subpaths":["Cache","chromium"],"must_keep_subpaths":[]}"""
                    }
                }
            }
        });

        var handler = new StubHttpMessageHandler(fakeAiJson);
        var advisor = new OpenAiCompatibleAdvisorService(new SafetyGuard(), new FakePlatformService(), new HttpClient(handler));

        var diag = await advisor.DiagnoseDirectoryAsync(mixedDir, loaded);
        Assert.True(diag.Success);
        Assert.True(diag.OverriddenBySafetyGuard);
        Assert.NotEqual("Safe", diag.FinalRiskLevel);
        Assert.DoesNotContain("chromium", diag.SafeToCleanSubpaths);
        Assert.Contains("Cache", diag.SafeToCleanSubpaths);
    }

    [Fact]
    public void SafetyGuard_Blocks_CredentialFolders_SystemApps_And_NonAppDataUpdater()
    {
        var guard = new SafetyGuard();
        Assert.True(guard.IsProtectedPath(@"C:\Users\alice\.ssh"));
        Assert.True(guard.IsProtectedPath(@"C:\Users\alice\.aws\credentials"));
        Assert.True(guard.IsProtectedPath(@"C:\Program Files\WindowsApps\OpenAI.Codex"));
        Assert.True(guard.IsProtectedPath(@"C:\System Volume Information"));

        var fakeUpdater = Path.Combine(_tempRoot, "my-app-updater");
        Directory.CreateDirectory(fakeUpdater);
        File.WriteAllBytes(Path.Combine(fakeUpdater, "app.exe"), new byte[1024]);
        var check = guard.EvaluateDeleteTarget(fakeUpdater, isDirectory: true, clearContentsOnly: true, new SystemHealthStatusDto());
        Assert.False(check.IsAllowed);
    }

    [Fact]
    public void MigrationSwitch_Refuses_WhenSourceChangedAfterCopy()
    {
        var db = new SqliteDatabase(Path.Combine(_tempRoot, "mig_drift.db"));
        var stateRepo = new SqliteMigrationStateRepository(db);
        var platform = new FakePlatformService { AppClosed = true };
        var formatter = new ByteSizeFormatter();

        var executor = new MigrationExecutorService(new MigrationPrecheckService(platform, formatter), stateRepo);
        var switcher = new MigrationSwitchService(platform, stateRepo);

        var src = Path.Combine(_tempRoot, "WeChat_Drift");
        var dst = Path.Combine(_tempRoot, "TargetD", "WeChat_Drift");
        Directory.CreateDirectory(src);
        File.WriteAllBytes(Path.Combine(src, "old.jpg"), new byte[1024]);

        var candidate = new MigrationCandidateDto
        {
            AppName = "微信",
            DisplayName = "FileStorage",
            SourcePath = src,
            SuggestedTargetPath = dst,
            SizeBytes = 1024
        };

        Assert.True(executor.ExecuteCopy(candidate).Success);

        File.WriteAllBytes(Path.Combine(src, "new_after_copy.jpg"), new byte[2048]);

        var switchRes = switcher.SwitchToJunction(candidate);
        Assert.False(switchRes.Success);
        Assert.Contains("新写入", switchRes.Message);
    }

    [Fact]
    public void DevAndAiCacheAdapter_NeverIncludes_WinGetPackages()
    {
        var fakeLocal = Path.Combine(_tempRoot, "FakeLocal");
        var wingetPkgs = Path.Combine(fakeLocal, "Microsoft", "WinGet", "Packages", "SomePortableApp");
        Directory.CreateDirectory(wingetPkgs);
        File.WriteAllBytes(Path.Combine(wingetPkgs, "tool.exe"), new byte[2 * 1024 * 1024]);

        var adapter = new DevAndAiCacheAdapter(userProfileOverride: _tempRoot, localAppDataOverride: fakeLocal);
        var items = adapter.DiscoverCleanupCandidates(new SystemHealthStatusDto());
        Assert.DoesNotContain(items, c => c.FullPath.Contains("WinGet", StringComparison.OrdinalIgnoreCase));
    }

    private sealed class FakePlatformService : ISystemPlatformService
    {
        public bool AppClosed { get; set; } = true;
        public int MoveToRecycleBinCalls { get; private set; }
        public int PermanentDeleteCalls { get; private set; }
        public SystemHealthStatusDto GetSystemHealth() => new();
        public IReadOnlyList<DriveTargetDto> GetAvailableTargetDrives() => [];
        public string GetPreferredTargetDriveRoot() => string.Empty;
        public bool IsApplicationClosed(string appName) => AppClosed;
        public IReadOnlyList<string> GetRunningProcessNames() => [];
        public long GetDriveAvailableFreeBytes(string path) => 50L * 1024 * 1024 * 1024;
        public void MoveToRecycleBin(string path, bool isDirectory)
        {
            MoveToRecycleBinCalls++;
            if (isDirectory && Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else if (File.Exists(path)) File.Delete(path);
        }
        public void DeletePermanently(string path, bool isDirectory)
        {
            PermanentDeleteCalls++;
            if (isDirectory && Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else if (File.Exists(path)) File.Delete(path);
        }
        public void CreateDirectoryJunction(string linkPath, string targetPath) => Directory.CreateSymbolicLink(linkPath, targetPath);
        public (bool Success, string Message) RunElevatedDismComponentCleanup() => (true, "OK");
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly string _responseJson;
        public StubHttpMessageHandler(string responseJson) => _responseJson = responseJson;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responseJson, Encoding.UTF8, "application/json")
            });
        }
    }
}
