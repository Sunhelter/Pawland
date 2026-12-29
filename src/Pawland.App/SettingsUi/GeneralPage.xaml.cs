using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Pawland.App.Diagnostics;
using Pawland.Core.Diagnostics;
using Pawland.Core.Settings;
using Pawland.Native.Hosting;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 通用设置页
/// </summary>
internal sealed partial class GeneralPage : UserControl, ISettingsPage
{
    private readonly SettingsSession _session;
    private readonly StartupRegistration _startupRegistration;
    private readonly PawlandStorageLocator _storageLocator;

    private CancellationTokenSource? _startupOperationCts;
    private bool _loading = true;
    private bool _cleanupRunning;
    private bool _startupUpdating;
    private bool _storageUpdating;

    public GeneralPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;

        AppBuildProfile profile = AppBuildProfile.Current;
        _startupRegistration = new StartupRegistration(profile.StartupTaskId, profile.StartupRegistryValueName);
        _storageLocator = session.StorageLocator ?? new PawlandStorageLocator(
            PawlandPaths.DefaultSettingsDirectory,
            AppContext.BaseDirectory,
            StartupRegistration.IsPackagedEnvironment());

        string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.1";
        VersionText.Text = AppBuildProfile.Current.IsDebug
            ? $"{version} · 开发版"
            : version;
        Refresh();
        _loading = false;
    }

    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        UpdateStorageLocationUi();

        DiagnosticsSettings diagnostics = _session.Settings.Diagnostics;

        if (!SettingsWindow.SelectComboItemByTag(LogLevelBox, diagnostics.MinimumLevel))
        {
            LogLevelBox.SelectedIndex = 3;
        }

        MaxSizeBox.Maximum = RetentionPolicy.MaxSizeValueLimit;
        MaxSizeBox.Text = diagnostics.MaxSizeValue.ToString(CultureInfo.InvariantCulture);
        RetentionBox.Maximum = RetentionPolicy.MaxRetentionValue(diagnostics.RetentionUnit);
        RetentionBox.Text = diagnostics.RetentionValue.ToString(CultureInfo.InvariantCulture);
        SelectSegment(MaxSizeUnitHost, diagnostics.MaxSizeUnit.ToString());
        SelectSegment(RetentionUnitHost, diagnostics.RetentionUnit.ToString());
        SelectSegment(ThemeModeHost, _session.Settings.ThemeMode.ToString());
        RunAtStartupSwitch.IsChecked = _session.Settings.Startup.RunAtStartup;

        _loading = wasLoading;

        if (!_startupUpdating)
        {
            _ = RefreshStartupStateAsync();
        }
    }

    public void Detach() => CancelPendingStartupOperation();

    private void OnOpenDataDirectoryClick(object sender, RoutedEventArgs e)
        => ShowError(SettingsSession.TryOpenDirectory(PawlandPaths.SettingsDirectory));

    private async void OnChangeDataDirectoryClick(object sender, RoutedEventArgs e)
    {
        if (_storageUpdating)
        {
            return;
        }

        string activeDirectory = PawlandPaths.SettingsDirectory;
        string initialDirectory = Directory.Exists(activeDirectory)
            ? activeDirectory
            : Directory.Exists(_storageLocator.DefaultDirectory)
                ? _storageLocator.DefaultDirectory
                : AppContext.BaseDirectory;

        var dialog = new OpenFolderDialog
        {
            Title = "选择数据存储目录",
            InitialDirectory = initialDirectory,
            Multiselect = false,
        };

        Window? owner = Window.GetWindow(this);
        bool? selected = owner is not null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (selected != true)
        {
            return;
        }

        await SwitchStorageDirectoryAsync(dialog.FolderName, isRestoringDefault: false);
    }

    private async void OnRestoreDefaultDirectoryClick(object sender, RoutedEventArgs e)
    {
        if (_storageUpdating)
        {
            return;
        }

        await SwitchStorageDirectoryAsync(_storageLocator.DefaultDirectory, isRestoringDefault: true);
    }

    private async Task SwitchStorageDirectoryAsync(string targetDirectory, bool isRestoringDefault)
    {
        string sourceDirectory = PawlandPaths.SettingsDirectory;

        if (isRestoringDefault && AreSamePath(sourceDirectory, _storageLocator.DefaultDirectory))
        {
            StoragePointerWriteResult resetResult = _storageLocator.ResetToDefault();
            if (!resetResult.Succeeded)
            {
                ShowError(resetResult.ErrorMessage);
                return;
            }

            _session.PendingStorageDirectory = null;
            UpdateStorageLocationUi();
            SettingsWindow.TryShowHint(this, "已恢复默认存储目录");
            return;
        }

        StorageMigrationValidation validation = StorageDirectoryMigrator.ValidateTarget(sourceDirectory, targetDirectory);
        if (!validation.IsValid || string.IsNullOrEmpty(validation.NormalizedTargetDirectory))
        {
            ShowError(validation.ErrorMessage);
            return;
        }

        string normalizedTarget = validation.NormalizedTargetDirectory;
        bool targetIsDefault = isRestoringDefault || AreSamePath(normalizedTarget, _storageLocator.DefaultDirectory);

        ExistingTargetConfigPolicy policy = ExistingTargetConfigPolicy.OverwriteWithCurrent;
        Window? owner = Window.GetWindow(this);
        if (validation.TargetHasExistingSettings)
        {
            ExistingTargetConfigPolicy? choice = StoragePromptDialog.PromptConflict(owner, normalizedTarget);
            if (choice is null)
            {
                return;
            }

            policy = choice.Value;
        }

        _storageUpdating = true;
        SetStorageButtonsEnabled(false);

        StorageMigrationResult migration;
        try
        {
            migration = await Task.Run(
                () => StorageDirectoryMigrator.Migrate(sourceDirectory, normalizedTarget, policy),
                _session.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _storageUpdating = false;
            if (!_session.IsClosed && IsLoaded)
            {
                SetStorageButtonsEnabled(true);
            }
        }

        if (_session.IsClosed || !IsLoaded)
        {
            return;
        }

        if (!migration.Succeeded)
        {
            ShowError(migration.ErrorMessage);
            return;
        }

        StoragePointerWriteResult pointerResult = targetIsDefault
            ? _storageLocator.ResetToDefault()
            : _storageLocator.SaveTargetDirectory(normalizedTarget);

        if (!pointerResult.Succeeded)
        {
            ShowError(pointerResult.ErrorMessage);
            return;
        }

        _session.PendingStorageDirectory = normalizedTarget;
        UpdateStorageLocationUi();

        string restartMessage = targetIsDefault
            ? $"已恢复默认存储目录「{normalizedTarget}」。需要重启 Pawland，全部功能才会切换到默认目录。"
            : $"数据已迁移至「{normalizedTarget}」。需要重启 Pawland，全部功能才会切换到新目录。";

        if (StoragePromptDialog.PromptRestart(owner, restartMessage))
        {
            ShowError(_session.TryRestartApplication());
        }
    }

    private void UpdateStorageLocationUi()
    {
        string activeDirectory = PawlandPaths.SettingsDirectory;
        ConfigPathText.Text = activeDirectory;

        bool persisted = !string.IsNullOrEmpty(_session.SettingsFilePath);
        string? pending = _session.PendingStorageDirectory;
        if (string.IsNullOrWhiteSpace(pending))
        {
            string resolvedDirectory = _storageLocator.Resolve().ActiveDirectory;
            if (!AreSamePath(resolvedDirectory, activeDirectory))
            {
                pending = resolvedDirectory;
            }
        }

        bool hasPending = !string.IsNullOrWhiteSpace(pending) && !AreSamePath(pending, activeDirectory);

        if (!persisted)
        {
            ConfigPathHint.Text = "本次会话未启用配置存储，改动只在本次运行内生效";
            ConfigPathHint.Visibility = Visibility.Visible;
        }
        else if (hasPending)
        {
            ConfigPathHint.Text = $"已准备迁移至「{pending}」，重启 Pawland 后生效";
            ConfigPathHint.Visibility = Visibility.Visible;
        }
        else
        {
            ConfigPathHint.Text = string.Empty;
            ConfigPathHint.Visibility = Visibility.Collapsed;
        }

        bool isActiveCustom = !AreSamePath(activeDirectory, _storageLocator.DefaultDirectory);
        bool isPendingCustom = !string.IsNullOrWhiteSpace(pending)
            && !AreSamePath(pending, _storageLocator.DefaultDirectory);
        bool canRestoreDefault = hasPending ? isPendingCustom : isActiveCustom;

        RestoreDefaultDirectoryButton.Visibility = canRestoreDefault
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void SetStorageButtonsEnabled(bool enabled)
    {
        RestoreDefaultDirectoryButton.IsEnabled = enabled;
        ChangeDataDirectoryButton.IsEnabled = enabled;
        OpenDataDirectoryButton.IsEnabled = enabled;
    }

    private static bool AreSamePath(string first, string second)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
            StringComparison.OrdinalIgnoreCase);

    private void OnLogLevelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(LogLevelBox.SelectedItem, out LogLevel level))
        {
            return;
        }

        DiagnosticsSettings diagnostics = _session.Settings.Diagnostics;
        if (diagnostics.MinimumLevel == level)
        {
            return;
        }

        diagnostics.MinimumLevel = level;

        // 直接更新运行期日志实例的最低级别，无需重启应用。
        if (_session.Composition is { } composition)
        {
            composition.Diagnostics.MinimumLevel = level;
        }

        UiInteractionLogger.LogInput("GeneralPage", "LogLevelBox", $"level={level}");
        ShowError(_session.SaveAndApply());
    }

    private void OnMaxSizeUnitChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out LogSizeUnit unit))
        {
            return;
        }

        DiagnosticsSettings diagnostics = _session.Settings.Diagnostics;
        if (diagnostics.MaxSizeUnit == unit)
        {
            return;
        }

        diagnostics.MaxSizeUnit = unit;
        ApplyPolicyAndSave();
    }

    private void OnRetentionUnitChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out LogRetentionUnit unit))
        {
            return;
        }

        DiagnosticsSettings diagnostics = _session.Settings.Diagnostics;
        if (diagnostics.RetentionUnit == unit)
        {
            return;
        }

        // 切换单位时同步收窄上限并钳位当前值，防止界面与实际策略不一致。
        int maxValue = RetentionPolicy.MaxRetentionValue(unit);
        diagnostics.RetentionUnit = unit;
        diagnostics.RetentionValue = Math.Clamp(diagnostics.RetentionValue, RetentionPolicy.MinValue, maxValue);
        RetentionBox.Maximum = maxValue;
        RetentionBox.Text = diagnostics.RetentionValue.ToString(CultureInfo.InvariantCulture);

        ApplyPolicyAndSave();
    }

    private void OnThemeModeChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !SettingsWindow.TryParseTag(sender, out AppThemeMode mode))
        {
            return;
        }

        if (_session.Settings.ThemeMode == mode)
        {
            return;
        }

        _session.Settings.ThemeMode = mode;
        ShowError(_session.SaveAndApply());
    }

    private void OnRunAtStartupChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || _startupUpdating)
        {
            return;
        }

        bool wanted = RunAtStartupSwitch.IsChecked == true;
        _ = ApplyStartupToggleAsync(wanted);
    }

    private async Task RefreshStartupStateAsync()
    {
        CancelPendingStartupOperation();
        CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
        _startupOperationCts = cts;

        try
        {
            StartupRegistrationState state = await _startupRegistration.GetStateAsync(cts.Token);
            if (cts.IsCancellationRequested || _session.IsClosed || _startupUpdating)
            {
                return;
            }

            if (state == StartupRegistrationState.Unavailable)
            {
                return;
            }

            bool actualEnabled = state == StartupRegistrationState.Enabled;
            SetRunAtStartupSwitch(actualEnabled);

            if (_session.Settings.Startup.RunAtStartup != actualEnabled)
            {
                _session.Settings.Startup.RunAtStartup = actualEnabled;
                ShowError(_session.SaveAndApply());
            }
        }
        catch (OperationCanceledException)
        {
            // 页面已关闭或刷新被新操作取代。
        }
        finally
        {
            if (ReferenceEquals(_startupOperationCts, cts))
            {
                _startupOperationCts = null;
            }

            cts.Dispose();
        }
    }

    private async Task ApplyStartupToggleAsync(bool wanted)
    {
        CancelPendingStartupOperation();
        CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_session.Token);
        _startupOperationCts = cts;

        _startupUpdating = true;
        RunAtStartupSwitch.IsEnabled = false;

        try
        {
            StartupRegistrationState state = await _startupRegistration.SetEnabledAsync(wanted, cts.Token);
            if (cts.IsCancellationRequested || _session.IsClosed)
            {
                return;
            }

            bool actualEnabled = state == StartupRegistrationState.Enabled;
            SetRunAtStartupSwitch(actualEnabled);

            if (_session.Settings.Startup.RunAtStartup != actualEnabled)
            {
                _session.Settings.Startup.RunAtStartup = actualEnabled;
                ShowError(_session.SaveAndApply());
            }

            if (actualEnabled != wanted)
            {
                SettingsWindow.TryShowHint(this, FormatStartupFailureHint(state, wanted));
            }
        }
        catch (OperationCanceledException)
        {
            // 页面已关闭或切换被新操作取代。
        }
        finally
        {
            _startupUpdating = false;

            if (ReferenceEquals(_startupOperationCts, cts))
            {
                _startupOperationCts = null;
            }

            cts.Dispose();

            if (!_session.IsClosed)
            {
                RunAtStartupSwitch.IsEnabled = true;
            }
        }
    }

    private void CancelPendingStartupOperation()
    {
        if (_startupOperationCts is not { } cts)
        {
            return;
        }

        _startupOperationCts = null;
        cts.Cancel();
    }

    private void SetRunAtStartupSwitch(bool isChecked)
    {
        bool wasLoading = _loading;
        _loading = true;
        RunAtStartupSwitch.IsChecked = isChecked;
        _loading = wasLoading;
    }

    private static string FormatStartupFailureHint(StartupRegistrationState state, bool wanted) => state switch
    {
        StartupRegistrationState.DisabledByUser => "已在 Windows 启动应用中禁用，请在系统设置中重新开启",
        StartupRegistrationState.DisabledByPolicy => "开机自启动受系统策略限制，无法更改",
        _ => wanted
            ? "无法开启开机自启动，请检查系统权限或启动项设置"
            : "无法关闭开机自启动，请检查系统权限或启动项设置",
    };

    private void OnMaxSizeCommitted(object? sender, EventArgs e)
        => CommitRetentionValue(MaxSizeBox, isMaxSize: true);

    private void OnRetentionCommitted(object? sender, EventArgs e)
        => CommitRetentionValue(RetentionBox, isMaxSize: false);

    private void CommitRetentionValue(SettingsNumberBox box, bool isMaxSize)
    {
        if (_loading)
        {
            return;
        }

        DiagnosticsSettings diagnostics = _session.Settings.Diagnostics;
        int current = isMaxSize ? diagnostics.MaxSizeValue : diagnostics.RetentionValue;
        int candidate = ParsePositive(box.Text, current);

        RetentionPolicy policy = new RetentionPolicy(
            isMaxSize ? candidate : diagnostics.MaxSizeValue,
            diagnostics.MaxSizeUnit,
            isMaxSize ? diagnostics.RetentionValue : candidate,
            diagnostics.RetentionUnit).Normalized();

        int normalized = isMaxSize ? policy.MaxSizeValue : policy.RetentionValue;
        box.Text = normalized.ToString(CultureInfo.InvariantCulture);

        if (normalized == current)
        {
            return;
        }

        if (isMaxSize)
        {
            diagnostics.MaxSizeValue = normalized;
        }
        else
        {
            diagnostics.RetentionValue = normalized;
        }

        UiInteractionLogger.LogInput(
            "GeneralPage",
            isMaxSize ? "MaxSizeBox" : "RetentionBox",
            string.Create(CultureInfo.InvariantCulture, $"value={normalized}"));
        ApplyPolicyAndSave();
    }

    private async void OnCleanupClick(object sender, RoutedEventArgs e)
    {
        if (_cleanupRunning)
        {
            return;
        }

        if (_session.Composition is not { } composition)
        {
            ShowCleanupResult("当前无法访问日志目录，请稍后重试");
            return;
        }

        _cleanupRunning = true;
        CleanupButton.IsEnabled = false;
        ShowCleanupResult("正在清理…");

        LogCleanupResult result;
        try
        {
            result = await Task.Run(composition.Diagnostics.CleanupNow, _session.Token);
        }
        catch (OperationCanceledException)
        {
            // 窗口已关闭，不再访问界面控件。
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FinishCleanup();
            ShowCleanupResult($"清理日志失败：{ex.Message}");
            return;
        }

        FinishCleanup();

        ShowCleanupResult(result.HasDeletedFiles
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"已清理 {result.DeletedFiles} 个日志文件，释放 {FormatBytes(result.FreedBytes)}")
            : "没有可清理的日志文件");
    }

    private void ApplyPolicyAndSave()
    {
        if (_session.Composition is { } composition)
        {
            composition.Diagnostics.Policy = _session.Settings.Diagnostics.ToRetentionPolicy();
        }

        ShowError(_session.SaveAndApply());
    }

    private void FinishCleanup()
    {
        _cleanupRunning = false;

        if (_session.IsClosed || !IsLoaded)
        {
            return;
        }

        CleanupButton.IsEnabled = true;
    }

    private void ShowCleanupResult(string text)
    {
        if (!_session.IsClosed)
        {
            CleanupResultText.Text = text;
            CleanupResultText.Visibility = string.IsNullOrWhiteSpace(text)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
    }

    private static void SelectSegment(Border host, string tag)
    {
        if (host.Child is not Panel panel)
        {
            return;
        }

        foreach (UIElement child in panel.Children)
        {
            if (child is RadioButton radio)
            {
                radio.IsChecked = SettingsWindow.TryReadTag(radio, out string value)
                    && string.Equals(value, tag, StringComparison.Ordinal);
            }
        }
    }

    private static int ParsePositive(string text, int fallback)
        => int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value > 0
            ? value
            : fallback;

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        }

        string[] units = ["KB", "MB", "GB"];
        double value = bytes;
        int unit = -1;

        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return string.Create(CultureInfo.InvariantCulture, $"{value:0.#} {units[unit]}");
    }

    private void ShowError(string? error)
    {
        if (!string.IsNullOrEmpty(error))
        {
            SettingsWindow.TryShowHint(this, error);
        }
    }
}
