using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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

    private CancellationTokenSource? _startupOperationCts;
    private bool _loading = true;
    private bool _cleanupRunning;
    private bool _startupUpdating;

    public GeneralPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;

        AppBuildProfile profile = AppBuildProfile.Current;
        _startupRegistration = new StartupRegistration(profile.StartupTaskId, profile.StartupRegistryValueName);

        // 展示数据根目录：配置、缓存、凭据与日志均位于此目录下。
        ConfigPathText.Text = PawlandPaths.SettingsDirectory;

        bool persisted = !string.IsNullOrEmpty(session.SettingsFilePath);
        ConfigPathHint.Text = persisted
            ? string.Empty
            : "本次会话未启用配置存储，改动只在本次运行内生效。";
        ConfigPathHint.Visibility = persisted ? Visibility.Collapsed : Visibility.Visible;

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
            ShowCleanupResult("当前无法访问日志目录，请稍后重试。");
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
                $"已清理 {result.DeletedFiles} 个日志文件，释放 {FormatBytes(result.FreedBytes)}。")
            : "没有可清理的日志文件。");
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
            SettingsWindow.TryShowHint(this, error.TrimEnd('。'));
        }
    }
}
