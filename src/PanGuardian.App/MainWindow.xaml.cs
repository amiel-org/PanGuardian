using System.IO;
using System.Windows;
using System.Windows.Controls;
using PanGuardian.Adapters.Sources;
using PanGuardian.App.ViewModels;
using PanGuardian.Application.Orchestrators;
using PanGuardian.Application.Services;
using PanGuardian.Contracts.Dtos;
using PanGuardian.Domain.Enums;
using PanGuardian.Domain.Interfaces;
using PanGuardian.Infrastructure.Ai;
using PanGuardian.Infrastructure.Persistence;
using PanGuardian.Infrastructure.System;

namespace PanGuardian.App;

public partial class MainWindow : Window
{
    private readonly DashboardOrchestrator _orchestrator;
    private readonly MainViewModel _vm;
    private CancellationTokenSource? _activeCts;
    private bool _initialized;
    private readonly AiDriveCleanupPlanner _aiDrivePlanner;
    private DashboardSnapshotDto? _latestSnapshot;
    private IReadOnlyList<CleanupCandidateDto> _latestCleanupCandidates = [];
    private AiDriveCleanupPlanDto? _currentAiDrivePlan;

    public MainWindow()
    {
        InitializeComponent();

        var db = new SqliteDatabase();
        var snapRepo = new SqliteSnapshotRepository(db);
        var migRepo = new SqliteMigrationStateRepository(db);
        var platform = new WindowsPlatformService();
        var formatter = new ByteSizeFormatter();
        var safetyGuard = new SafetyGuard();
        var aiStore = new DpapiAiConfigStore();
        var aiAdvisor = new OpenAiCompatibleAdvisorService(safetyGuard, platform);
        _aiDrivePlanner = new AiDriveCleanupPlanner(safetyGuard);

        ISourceAdapter[] adapters =
        [
            new WindowsSystemAdapter(),
            new DevAndAiCacheAdapter(),
            new BrowserCacheAdapter(),
            new WeChatAdapter(),
            new WeComAdapter(),
            new DesktopAndDownloadsAdapter()
        ];

        var scanner = new WindowsScannerService(adapters, snapRepo, platform, safetyGuard, formatter);
        var cleanup = new CleanupService(adapters, safetyGuard, platform, snapRepo, formatter);
        var planner = new MigrationPlannerService(platform, migRepo);
        var prechecker = new MigrationPrecheckService(platform, formatter);
        var executor = new MigrationExecutorService(prechecker, migRepo);
        var switcher = new MigrationSwitchService(platform, migRepo);
        var rollback = new MigrationRollbackExecutorService(platform, migRepo);

        _orchestrator = new DashboardOrchestrator(
            scanner, cleanup, planner, executor, switcher, rollback,
            aiStore, aiAdvisor, platform, formatter);

        _vm = new MainViewModel();
        DataContext = _vm;
        LoadAiConfigIntoUi();

        Loaded += OnWindowLoaded;
        Closed += (_, _) => _activeCts?.Dispose();
    }

    private void LoadAiConfigIntoUi()
    {
        var cfg = _orchestrator.AiConfigStore.Load();
        _vm.AiBaseUrl = cfg.BaseUrl;
        _vm.AiModel = cfg.Model;
        _vm.AiMaskUserPaths = cfg.MaskUserPaths;
        ApiKeyBox.Password = cfg.ApiKey;
        _vm.AiConfigStorageHint = $"本地配置文件：{_orchestrator.AiConfigStore.GetStoragePath()}";
        _vm.AiConfigStatusText = cfg.IsConfigured ? "已加载本地加密配置（可点击测试连通性）" : "未配置 API Key（本地扫描/清理/迁移可正常离线使用）";
    }

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized) return;
        _initialized = true;
        await RunFullRefreshAsync(ScanMode.Quick);
    }

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out var idx))
        {
            _vm.ActiveSectionIndex = idx;
        }
    }

    private void OnSuggestionActionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        _vm.ActiveSectionIndex = btn.Tag?.ToString() switch
        {
            "Space" => 1,
            "Cleanup" => 2,
            "Migration" => 3,
            "Settings" => 4,
            _ => 0
        };
    }

    private void OnCancelBusyClick(object sender, RoutedEventArgs e)
    {
        _activeCts?.Cancel();
        _vm.BusyMessage = "正在取消当前任务...";
    }

    private async void OnQuickScanClick(object sender, RoutedEventArgs e) => await RunFullRefreshAsync(ScanMode.Quick);
    private async void OnDeepScanClick(object sender, RoutedEventArgs e) => await RunFullRefreshAsync(ScanMode.Deep);

    private async Task RunFullRefreshAsync(ScanMode mode)
    {
        if (_vm.IsBusy) return;

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;

        _vm.IsBusy = true;
        _vm.BusyPercent = 5;
        _vm.BusyMessage = mode == ScanMode.Deep ? "正在执行深度穿透扫描..." : "正在执行快速空间扫描...";

        var progress = new Progress<ScanProgressDto>(p =>
        {
            _vm.BusyMessage = p.Stage;
            _vm.BusyPercent = p.Percent;
        });

        try
        {
            var snap = await _orchestrator.ScanAsync(mode, progress, ct);
            _latestSnapshot = snap;
            _vm.ApplySnapshot(snap, _orchestrator.Formatter);

            var candidates = await _orchestrator.Cleanup.ScanCandidatesAsync(ct);
            _latestCleanupCandidates = candidates;
            _currentAiDrivePlan = null;
            _vm.ClearAiDrivePlan();
            _vm.ApplyCleanupCandidates(candidates, _orchestrator.Formatter);

            var migPlan = await Task.Run(() => _orchestrator.MigrationPlanner.BuildPlan(_vm.SelectedTargetDrive), ct);
            _vm.ApplyMigrationPlan(migPlan, _orchestrator.Formatter);
        }
        catch (OperationCanceledException)
        {
            _vm.BusyMessage = "已取消扫描。";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"扫描过程出现异常：{ex.Message}", "扫描提示", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            _vm.IsBusy = false;
            _vm.BusyPercent = 0;
        }
    }

    private async void OnScanCleanupClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy) return;
        _vm.IsBusy = true;
        _vm.BusyMessage = "正在重新计算可清理候选...";
        try
        {
            var candidates = await _orchestrator.Cleanup.ScanCandidatesAsync();
            _latestCleanupCandidates = candidates;
            _currentAiDrivePlan = null;
            _vm.ClearAiDrivePlan();
            _vm.ApplyCleanupCandidates(candidates, _orchestrator.Formatter);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "扫描失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _vm.IsBusy = false;
        }
    }

    private void OnCleanupSelectionChanged(object sender, RoutedEventArgs e)
        => _vm.UpdateCleanupSelectionSummary(_orchestrator.Formatter);

    private async void OnExecuteCleanupClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy) return;
        var selected = _vm.CleanupCandidates.Where(c => c.IsSelected).Select(c => c.Raw).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show(this, "请至少勾选一项可清理缓存。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var estSize = _orchestrator.Formatter.FormatBytes(selected.Sum(x => x.SizeBytes));
        var modeDesc = _vm.PermanentDeleteDirectly
            ? "直接彻底删除选中缓存（不可从回收站还原，立即释放磁盘空间，绝不触碰你回收站中的原有文件）"
            : "默认安全模式：仅移入回收站（可随时还原；清空回收站后正式释放空间）";

        var confirm = MessageBox.Show(
            this,
            $"确认清理选中的 {selected.Count} 个项目（预计 {estSize}）？\n\n处理方式：{modeDesc}\n每项清理前都会经过本地安全红线二次校验，并实测清理前后真实空间。",
            "确认安全清理",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        _vm.IsBusy = true;
        _vm.BusyMessage = "正在执行安全清理并实测核验...";
        var progress = new Progress<ScanProgressDto>(p =>
        {
            _vm.BusyMessage = p.Stage;
            _vm.BusyPercent = p.Percent;
        });

        try
        {
            var result = await _orchestrator.Cleanup.ExecuteCleanupAsync(selected, _vm.PermanentDeleteDirectly, progress);
            _vm.CleanupBannerText = result.Summary;

            var detailLines = string.Join("\n", result.Outcomes.Take(10).Select(o => $"• {o.Name}：{o.Message}"));
            MessageBox.Show(this, $"{result.Summary}\n\n{detailLines}", "实测清理报告", MessageBoxButton.OK, MessageBoxImage.Information);

            var refreshed = await _orchestrator.Cleanup.ScanCandidatesAsync();
            _vm.ApplyCleanupCandidates(refreshed, _orchestrator.Formatter);
            _vm.RefreshDriveSpaceQuick(_orchestrator.Formatter);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"清理失败：{ex.Message}", "清理错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _vm.IsBusy = false;
        }
    }

    private async void OnArchiveDesktopClick(object sender, RoutedEventArgs e)
        => await RunArchiveAsync("桌面", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));

    private async void OnArchiveDownloadsClick(object sender, RoutedEventArgs e)
        => await RunArchiveAsync("下载", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));

    private async Task RunArchiveAsync(string label, string folder)
    {
        if (_vm.IsBusy) return;
        var targetDrive = string.IsNullOrWhiteSpace(_vm.SelectedTargetDrive)
            ? _orchestrator.Platform.GetPreferredTargetDriveRoot()
            : _vm.SelectedTargetDrive;

        if (string.IsNullOrWhiteSpace(targetDrive))
        {
            MessageBox.Show(this, "未检测到可用的非系统盘，无法执行归档。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(
            this,
            $"将扫描「{label}」顶层中超过 90 天未修改且 ≥ 100 MB 的文件，复制并校验后迁出到 {targetDrive}PanGuardianArchive\\{label}。\n\n确定继续吗？",
            $"确认归档{label}",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        _vm.IsBusy = true;
        _vm.BusyMessage = $"正在安全归档{label}旧大文件...";
        try
        {
            var res = await _orchestrator.Cleanup.ArchiveFolderOldFilesAsync(label, folder, targetDrive, minAgeDays: 90, minSizeBytes: 100L * 1024 * 1024);
            _vm.RefreshDriveSpaceQuick(_orchestrator.Formatter);
            MessageBox.Show(this, res.Summary, "归档结果", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally
        {
            _vm.IsBusy = false;
        }
    }

    private async void OnRunDriveAiDiagnosisClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy) return;
        if (_latestSnapshot is null)
        {
            MessageBox.Show(this, "请先完成一次系统盘扫描。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var cfg = BuildCurrentAiConfigFromUi();
        if (!cfg.IsConfigured)
        {
            MessageBox.Show(this, "请先到“设置与 API 配置”填写 Base URL、API Key 和 Model。", "未配置 AI", MessageBoxButton.OK, MessageBoxImage.Information);
            _vm.ActiveSectionIndex = 4;
            return;
        }

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;
        _currentAiDrivePlan = null;
        _vm.ClearAiDrivePlan();
        _vm.IsBusy = true;
        _vm.BusyPercent = 20;
        _vm.BusyMessage = "AI 正在深度分析整个系统盘，长输出会自动续写；完整推理可能需要几分钟，请稍候...";

        try
        {
            var diagnosis = await _orchestrator.AiAdvisor.DiagnoseDriveAsync(
                _latestSnapshot,
                _latestCleanupCandidates,
                cfg,
                ct);
            _vm.BusyPercent = 75;
            _vm.BusyMessage = "正在用本地安全红线复核 AI 清理白名单...";

            var plan = _aiDrivePlanner.Build(diagnosis, _latestSnapshot, _latestCleanupCandidates, _latestSnapshot.SystemHealth);
            if (!string.IsNullOrWhiteSpace(plan.RawRequestPreview))
            {
                _vm.AiMetadataPreview = plan.RawRequestPreview;
            }

            if (!plan.Success)
            {
                _vm.AiResultHeader = "整盘 AI 诊断失败";
                _vm.AiResultRiskBadge = "错误";
                _vm.AiResultBody = plan.ErrorMessage;
                _vm.AiSafetyGuardNote = string.Empty;
                return;
            }

            _currentAiDrivePlan = plan;
            _vm.ApplyAiDrivePlan(plan, _latestSnapshot, _orchestrator.Formatter);
        }
        catch (OperationCanceledException)
        {
            _vm.AiResultHeader = "已取消整盘 AI 诊断";
            _vm.AiResultBody = "未生成或执行任何清理计划。";
        }
        finally
        {
            _vm.IsBusy = false;
            _vm.BusyPercent = 0;
        }
    }

    private async void OnExecuteAiDrivePlanClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy || _currentAiDrivePlan is null || !_currentAiDrivePlan.HasExecutableItems) return;
        var plan = _currentAiDrivePlan;
        var items = plan.ExecutableCandidates;
        var modeDesc = _vm.PermanentDeleteDirectly
            ? "直接彻底删除（立即释放空间，不可从回收站恢复）"
            : "移入回收站（可恢复，清空回收站后正式释放空间）";
        var itemLines = string.Join("\n", items.Take(15).Select(x =>
            $"• {x.Name}｜{_orchestrator.Formatter.FormatBytes(x.SizeBytes)}\n  {x.FullPath}"));

        var confirm = MessageBox.Show(
            this,
            $"AI 已完成整盘分析并选择 {items.Count} 项，预计处理 {_orchestrator.Formatter.FormatBytes(plan.EstimatedBytes)}。\n\n{plan.Strategy}\n\n执行方式：{modeDesc}\n\n{itemLines}\n\n本地安全红线会逐项再次复核。确认让 AI 方案进入自动清理执行器吗？",
            "确认执行 AI 整盘清理方案",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        var ct = _activeCts.Token;
        _vm.IsBusy = true;
        _vm.BusyPercent = 5;
        _vm.BusyMessage = "正在执行 AI 清理方案并实测核验...";
        var progress = new Progress<ScanProgressDto>(p =>
        {
            _vm.BusyMessage = p.Stage;
            _vm.BusyPercent = p.Percent;
        });

        try
        {
            var result = await _orchestrator.Cleanup.ExecuteCleanupAsync(
                items,
                _vm.PermanentDeleteDirectly,
                progress,
                ct);
            var detailLines = string.Join("\n", result.Outcomes.Take(12).Select(o => $"• {o.Name}：{o.Message}"));

            _currentAiDrivePlan = null;
            _vm.ClearAiDrivePlan();
            _vm.AiResultHeader = "AI 整盘清理方案已执行";
            _vm.AiResultRiskBadge = $"成功 {result.SucceededCount} / 失败 {result.FailedCount} / 拦截 {result.BlockedCount}";
            _vm.AiResultBody = $"{result.Summary}\n\n{detailLines}";
            _vm.AiSafetyGuardNote = "以上为本地清理执行器的真实结果，不是模型估算；每个项目均记录清理前后大小与安全校验结果。";

            var refreshed = await _orchestrator.Cleanup.ScanCandidatesAsync(ct);
            _latestCleanupCandidates = refreshed;
            _vm.ApplyCleanupCandidates(refreshed, _orchestrator.Formatter);
            _vm.RefreshDriveSpaceQuick(_orchestrator.Formatter);
            _vm.CleanupBannerText = result.Summary;
            MessageBox.Show(this, $"{result.Summary}\n\n{detailLines}", "AI 清理实测报告", MessageBoxButton.OK,
                result.FailedCount == 0 ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            _vm.AiResultHeader = "AI 清理已取消";
            _vm.AiResultBody = "任务被取消；已经完成的子项目以 SQLite 审计记录为准。";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"AI 清理执行失败：{ex.Message}", "执行错误", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _vm.IsBusy = false;
            _vm.BusyPercent = 0;
        }
    }
    private void OnPreviewAiMetadataClick(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedDirectory is null)
        {
            MessageBox.Show(this, "请先在左侧列表选择一个目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var meta = _orchestrator.AiAdvisor.CollectMetadata(_vm.SelectedDirectory.FullPath, _vm.AiMaskUserPaths);
        _vm.AiMetadataPreview = _orchestrator.AiAdvisor.BuildPromptPreview(meta);
    }

    private async void OnRunAiDiagnosisClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy) return;
        _currentAiDrivePlan = null;
        _vm.ClearAiDrivePlan();
        if (_vm.SelectedDirectory is null)
        {
            MessageBox.Show(this, "请先在左侧列表选择一个目录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var cfg = BuildCurrentAiConfigFromUi();
        if (!cfg.IsConfigured)
        {
            MessageBox.Show(this, "请先到“设置与 API 配置”填写 Base URL、API Key 和 Model。", "未配置 AI", MessageBoxButton.OK, MessageBoxImage.Information);
            _vm.ActiveSectionIndex = 4;
            return;
        }

        _vm.IsBusy = true;
        _vm.BusyMessage = $"正在采集脱敏元数据并调用 AI 诊断：{_vm.SelectedDirectory.Name}...";
        try
        {
            var diag = await _orchestrator.AiAdvisor.DiagnoseDirectoryAsync(_vm.SelectedDirectory.FullPath, cfg);
            if (!string.IsNullOrWhiteSpace(diag.RawRequestPreview))
            {
                _vm.AiMetadataPreview = diag.RawRequestPreview;
            }

            if (!diag.Success)
            {
                _vm.AiResultHeader = "诊断失败";
                _vm.AiResultRiskBadge = "错误";
                _vm.AiResultBody = diag.ErrorMessage;
                _vm.AiSafetyGuardNote = string.Empty;
                return;
            }

            _vm.AiResultHeader = $"{diag.Classification}（{_vm.SelectedDirectory.Name}）";
            _vm.AiResultRiskBadge = diag.OverriddenBySafetyGuard
                ? $"红线修正 → {diag.FinalRiskLevel}"
                : $"风险：{diag.FinalRiskLevel}";

            var safeSubs = diag.SafeToCleanSubpaths.Count == 0 ? "无" : string.Join("、", diag.SafeToCleanSubpaths);
            var keepSubs = diag.MustKeepSubpaths.Count == 0 ? "无" : string.Join("、", diag.MustKeepSubpaths);

            _vm.AiResultBody = $"摘要：{diag.Summary}\n\n建议动作：{diag.RecommendedAction}\n\n可安全清理子目录：{safeSubs}\n必须保留项：{keepSubs}";
            _vm.AiSafetyGuardNote = diag.SafetyGuardNote;
        }
        finally
        {
            _vm.IsBusy = false;
        }
    }

    private async void OnTargetDriveChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || _vm.IsBusy || string.IsNullOrWhiteSpace(_vm.SelectedTargetDrive)) return;
        await RefreshMigrationAsync();
    }

    private async void OnRefreshMigrationClick(object sender, RoutedEventArgs e) => await RefreshMigrationAsync();

    private async Task RefreshMigrationAsync()
    {
        var plan = await Task.Run(() => _orchestrator.MigrationPlanner.BuildPlan(_vm.SelectedTargetDrive));
        _vm.ApplyMigrationPlan(plan, _orchestrator.Formatter);
    }

    private async void OnMigrationCopyClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy || sender is not FrameworkElement { DataContext: MigrationRowViewModel row }) return;

        var confirm = MessageBox.Show(
            this,
            $"第一步：安全复制并校验（不会删除原目录）\n\n项目：{row.DisplayName}\n源：{row.SourcePath}\n目标：{row.TargetPath}\n\n请确保 {row.AppName} 已完全退出。确定继续？",
            "确认复制迁移",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        _vm.IsBusy = true;
        _vm.BusyMessage = $"正在复制并校验：{row.DisplayName}...";
        try
        {
            var res = await Task.Run(() => _orchestrator.MigrationExecutor.ExecuteCopy(row.Raw));
            MessageBox.Show(this, res.Message, res.Success ? "复制校验通过" : "复制未通过", MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            await RefreshMigrationAsync();
        }
        finally
        {
            _vm.IsBusy = false;
        }
    }

    private async void OnMigrationSwitchClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy || sender is not FrameworkElement { DataContext: MigrationRowViewModel row }) return;

        var confirm = MessageBox.Show(
            this,
            $"第二步：切换原生 NTFS 目录联接\n\n原目录将重命名为 .pangd.backup 保留作回滚点，并在原路径建立联接指向 {row.TargetPath}。\n请再次确认 {row.AppName} 已完全退出！",
            "确认切换联接",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        _vm.IsBusy = true;
        _vm.BusyMessage = $"正在切换目录联接：{row.DisplayName}...";
        try
        {
            var res = await Task.Run(() => _orchestrator.MigrationSwitcher.SwitchToJunction(row.Raw));
            MessageBox.Show(this, $"{res.Message}\n\n备份路径：{res.BackupPath}", res.Success ? "切换成功" : "切换失败", MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            await RefreshMigrationAsync();
        }
        finally
        {
            _vm.IsBusy = false;
        }
    }

    private async void OnMigrationRollbackClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy || sender is not FrameworkElement { DataContext: MigrationRowViewModel row }) return;

        var confirm = MessageBox.Show(
            this,
            $"确认移除目录联接并将备份恢复至原路径？\n\n请确保 {row.AppName} 已退出。",
            "确认回滚",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        _vm.IsBusy = true;
        _vm.BusyMessage = $"正在回滚恢复：{row.DisplayName}...";
        try
        {
            var res = await Task.Run(() => _orchestrator.MigrationRollback.Restore(row.Raw));
            MessageBox.Show(this, res.Message, res.Success ? "回滚成功" : "回滚失败", MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
            await RefreshMigrationAsync();
        }
        finally
        {
            _vm.IsBusy = false;
        }
    }

    private AiConfigDto BuildCurrentAiConfigFromUi() => new()
    {
        BaseUrl = _vm.AiBaseUrl.Trim(),
        Model = _vm.AiModel.Trim(),
        ApiKey = ApiKeyBox.Password.Trim(),
        MaskUserPaths = _vm.AiMaskUserPaths
    };

    private void OnSaveAiConfigClick(object sender, RoutedEventArgs e)
    {
        var cfg = BuildCurrentAiConfigFromUi();
        _orchestrator.AiConfigStore.Save(cfg);
        _vm.AiConfigStatusText = cfg.IsConfigured
            ? "已通过 Windows DPAPI 加密保存配置。"
            : "已保存配置（API Key 为空，AI 诊断处于关闭状态）。";
    }

    private async void OnTestAiConfigClick(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy) return;
        var cfg = BuildCurrentAiConfigFromUi();
        _vm.IsBusy = true;
        _vm.BusyMessage = "正在测试 OpenAI 兼容接口连通性...";
        try
        {
            var res = await _orchestrator.AiAdvisor.TestConnectionAsync(cfg);
            _vm.AiConfigStatusText = res.Message;
            MessageBox.Show(this, res.Message, res.Success ? "连接成功" : "连接失败", MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            _vm.IsBusy = false;
        }
    }
}
