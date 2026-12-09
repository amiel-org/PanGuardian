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

        var wuPath = Path.Combine(_tempRoot, "Windows", "SoftwareDistribution", "Download");
        Directory.CreateDirectory(wuPath);
        var wuCheck = guard.EvaluateDeleteTarget(wuPath, true, true, rebootHealth);
        Assert.False(wuCheck.IsAllowed);
        Assert.Contains("RebootPending", wuCheck.Reason);

        var wuNormal = guard.EvaluateDeleteTarget(wuPath, true, true, normalHealth);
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

        var nonAppDataRoot = Path.Combine(AppContext.BaseDirectory, "NonAppDataTests_" + Guid.NewGuid().ToString("N"));
        var fakeUpdater = Path.Combine(nonAppDataRoot, "my-app-updater");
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

    [Fact]
    public async Task AiDriveAdvisor_AnalyzesWholeDrive_AndReturnsExecutableCandidateIds()
    {
        var snapshot = new DashboardSnapshotDto
        {
            DriveName = "C:",
            ScanMode = "Deep",
            TotalBytes = 500_000_000_000,
            UsedBytes = 420_000_000_000,
            FreeBytes = 80_000_000_000,
            TopDirectories =
            [
                new DirectoryNodeDto
                {
                    Name = ".codex",
                    FullPath = @"C:\Users\alice\.codex",
                    Category = "用户目录",
                    SizeBytes = 4_000_000_000,
                    Description = "Codex 混合目录"
                }
            ]
        };
        var candidates = new[]
        {
            new CleanupCandidateDto
            {
                Id = "cache-safe",
                Category = "开发缓存",
                Name = "测试缓存",
                FullPath = @"C:\Users\alice\AppData\Local\Demo\Cache",
                Tier = "A",
                SizeBytes = 100_000_000
            }
        };
        var response = JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new
                {
                    message = new
                    {
                        content = """{"overall_summary":"主要空间来自开发工具目录","strategy":"先清理明确缓存","auto_cleanup_candidate_ids":["cache-safe"],"deferred_candidate_ids":[],"directory_advice":[{"directory_id":"D001","risk_level":"Review","summary":"混合目录","recommended_action":"只清理明确缓存"}],"warnings":[]}"""
                    }
                }
            }
        });
        var advisor = new OpenAiCompatibleAdvisorService(
            new SafetyGuard(),
            new FakePlatformService(),
            new HttpClient(new StubHttpMessageHandler(response)));
        var config = new AiConfigDto { BaseUrl = "https://api.example.com/v1", Model = "test-model", ApiKey = "test-key" };

        var preview = advisor.BuildDrivePromptPreview(snapshot, candidates, maskUserPaths: true);
        Assert.Contains("cleanupCandidates", preview);
        Assert.Contains("topDirectories", preview);
        Assert.Contains("cache-safe", preview);
        Assert.DoesNotContain(@"C:\Users\alice", preview);

        var result = await advisor.DiagnoseDriveAsync(snapshot, candidates, config);
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("cache-safe", Assert.Single(result.AutoCleanupCandidateIds));
        Assert.Equal("D001", Assert.Single(result.DirectoryAdvice).DirectoryId);
        Assert.Equal("主要空间来自开发工具目录", result.OverallSummary);
    }

    [Fact]
    public void AiDriveCleanupPlanner_RejectsUnknownIdsAndAdminActions()
    {
        var safeDir = Path.Combine(_tempRoot, "Cache");
        Directory.CreateDirectory(safeDir);
        File.WriteAllBytes(Path.Combine(safeDir, "cache.bin"), new byte[2048]);
        var safe = new CleanupCandidateDto
        {
            Id = "safe-cache",
            Category = "缓存",
            Name = "安全缓存",
            FullPath = safeDir,
            Tier = "A",
            SizeBytes = 2048
        };
        var admin = new CleanupCandidateDto
        {
            Id = "admin-item",
            Category = "系统",
            Name = "管理员项目",
            FullPath = safeDir,
            Tier = "C",
            RequiresAdmin = true,
            SizeBytes = 2048
        };
        var diagnosis = new AiDriveDiagnosisDto
        {
            Success = true,
            OverallSummary = "整盘测试",
            Strategy = "只清理安全项",
            AutoCleanupCandidateIds = ["safe-cache", "admin-item", "model-invented-id"]
        };
        var planner = new AiDriveCleanupPlanner(new SafetyGuard());

        var plan = planner.Build(diagnosis, [safe, admin], new SystemHealthStatusDto());

        Assert.True(plan.Success);
        Assert.Equal("safe-cache", Assert.Single(plan.ExecutableCandidates).Id);
        Assert.Contains(plan.ValidationNotes, x => x.Contains("未知候选 ID"));
        Assert.Contains(plan.ValidationNotes, x => x.Contains("人工处理"));
        Assert.True(plan.HasExecutableItems);
        Assert.True(File.Exists(Path.Combine(safeDir, "cache.bin")));
    }
    [Fact]
    public void AiDriveCleanupPlanner_ExecutesOnlyWhitelistedDirectCacheChildren()
    {
        var mixed = Path.Combine(_tempRoot, ".codex");
        var temp = Path.Combine(mixed, ".tmp");
        var memories = Path.Combine(mixed, "memories");
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(memories);
        File.WriteAllBytes(Path.Combine(temp, "temp.bin"), new byte[4096]);
        File.WriteAllBytes(Path.Combine(memories, "important.txt"), new byte[128]);

        var snapshot = new DashboardSnapshotDto
        {
            DriveName = "C:",
            TopDirectories =
            [
                new DirectoryNodeDto
                {
                    Name = ".codex",
                    FullPath = mixed,
                    SizeBytes = 4224,
                    Category = "用户目录"
                }
            ]
        };
        var diagnosis = new AiDriveDiagnosisDto
        {
            Success = true,
            OverallSummary = "混合目录",
            Strategy = "只清缓存",
            DirectoryAdvice =
            [
                new AiDriveDirectoryAdviceDto
                {
                    DirectoryId = "D001",
                    Summary = "包含缓存和个人数据",
                    SafeToCleanSubpaths = [".tmp", "memories", "../outside", @"C:\absolute"]
                }
            ]
        };
        var planner = new AiDriveCleanupPlanner(new SafetyGuard());

        var plan = planner.Build(diagnosis, snapshot, [], new SystemHealthStatusDto());

        var item = Assert.Single(plan.ExecutableCandidates);
        Assert.Equal(temp, item.FullPath, ignoreCase: true);
        Assert.Equal(4096, item.SizeBytes);
        Assert.DoesNotContain(plan.ExecutableCandidates, x => x.FullPath.Contains("memories", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(plan.ValidationNotes, x => x.Contains("非白名单缓存子目录"));
        Assert.True(File.Exists(Path.Combine(temp, "temp.bin")));
        Assert.True(File.Exists(Path.Combine(memories, "important.txt")));
    }
    [Fact]
    public async Task AiDriveAdvisor_ReasoningOnlyLengthResponse_ReportsRealCause()
    {
        var response = JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new
                {
                    finish_reason = "length",
                    message = new { content = "", reasoning_content = new string('r', 256) }
                }
            }
        });
        var advisor = new OpenAiCompatibleAdvisorService(
            new SafetyGuard(), new FakePlatformService(), new HttpClient(new StubHttpMessageHandler(response)));
        var snapshot = new DashboardSnapshotDto { DriveName = "C:" };
        var config = new AiConfigDto { BaseUrl = "https://api.example.com/v1", Model = "test", ApiKey = "key" };

        var result = await advisor.DiagnoseDriveAsync(snapshot, [], config);

        Assert.False(result.Success);
        Assert.Contains("连续 4 轮", result.ErrorMessage);
        Assert.Contains("finish_reason=length", result.ErrorMessage);
        Assert.DoesNotContain("does not contain any JSON tokens", result.ErrorMessage);
    }

    [Fact]
    public async Task AiDriveAdvisor_SupportsTextPartContentArrays()
    {
        const string plan = "{\"overall_summary\":\"整盘正常\",\"strategy\":\"只清缓存\",\"auto_cleanup_candidate_ids\":[],\"deferred_candidate_ids\":[],\"directory_advice\":[],\"warnings\":[]}";
        var response = JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new
                {
                    finish_reason = "stop",
                    message = new { content = new[] { new { type = "text", text = plan } } }
                }
            }
        });
        var advisor = new OpenAiCompatibleAdvisorService(
            new SafetyGuard(), new FakePlatformService(), new HttpClient(new StubHttpMessageHandler(response)));
        var snapshot = new DashboardSnapshotDto { DriveName = "C:" };
        var config = new AiConfigDto { BaseUrl = "https://api.example.com/v1", Model = "test", ApiKey = "key" };

        var result = await advisor.DiagnoseDriveAsync(snapshot, [], config);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("整盘正常", result.OverallSummary);
    }
    [Fact]
    public async Task AiDriveAdvisor_AutomaticallyContinuesTruncatedJson()
    {
        const string first = "{\"overall_summary\":\"整盘\",\"strategy\":\"先";
        const string second = "清缓存\",\"auto_cleanup_candidate_ids\":[],\"deferred_candidate_ids\":[],\"directory_advice\":[],\"warnings\":[]}";
        var response1 = JsonSerializer.Serialize(new
        {
            choices = new[] { new { finish_reason = "length", message = new { content = first, reasoning_content = "analysis" } } }
        });
        var response2 = JsonSerializer.Serialize(new
        {
            choices = new[] { new { finish_reason = "stop", message = new { content = second, reasoning_content = "" } } }
        });
        var handler = new SequenceHttpMessageHandler(response1, response2);
        var advisor = new OpenAiCompatibleAdvisorService(
            new SafetyGuard(), new FakePlatformService(), new HttpClient(handler));
        var snapshot = new DashboardSnapshotDto { DriveName = "C:" };
        var config = new AiConfigDto { BaseUrl = "https://api.example.com/v1", Model = "test", ApiKey = "key" };

        var result = await advisor.DiagnoseDriveAsync(snapshot, [], config);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("先清缓存", result.Strategy);
        Assert.Equal(2, handler.RequestCount);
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
        public void CreateDirectoryJunction(string linkPath, string targetPath)
            => new PanGuardian.Infrastructure.System.WindowsPlatformService().CreateDirectoryJunction(linkPath, targetPath);
        public (bool Success, string Message) RunElevatedDismComponentCleanup() => (true, "OK");
    }

    private sealed class SequenceHttpMessageHandler : HttpMessageHandler
    {
        private readonly Queue<string> _responses;
        public int RequestCount { get; private set; }
        public SequenceHttpMessageHandler(params string[] responses) => _responses = new Queue<string>(responses);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            if (_responses.Count == 0) throw new InvalidOperationException("No stub response configured.");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_responses.Dequeue(), Encoding.UTF8, "application/json")
            });
        }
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
