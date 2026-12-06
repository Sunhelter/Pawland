using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Pawland.Core.Diagnostics;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的第一个分组：通用设置（ADR-0006）。
/// </summary>
/// <remarks>
/// <para>承载通用配置项：小猫显隐、数据与日志（文件位置、日志级别、容量上限、自动清理、手动清理）与版本信息。</para>
/// <para>开机自启动与主题切换暂未开放，界面上明确标注「即将推出」而不做成无效控件。</para>
/// <para>容量与期限的输入框只在失焦或回车时校验落盘，切换单位分段才即时生效，避免每次按键都写盘并清理目录。</para>
/// </remarks>
internal sealed partial class GeneralPage : UserControl, ISettingsPage
{
    private readonly SettingsSession _session;

    private bool _loading = true;
    private bool _cleanupRunning;

    /// <summary>初始化「通用设置」页面。</summary>
    /// <param name="session">设置会话，提供配置、小猫显隐与目录入口。</param>
    public GeneralPage(SettingsSession session)
    {
        ArgumentNullException.ThrowIfNull(session);

        InitializeComponent();

        _session = session;
        _session.PetVisibilityChanged += OnPetVisibilityChanged;

        // 显示的是数据目录本身：配置、缓存、凭据与日志都在它下面。
        ConfigPathText.Text = PawlandPaths.SettingsDirectory;

        bool persisted = !string.IsNullOrEmpty(session.SettingsFilePath);
        ConfigPathHint.Text = persisted
            ? string.Empty
            : "本次会话未启用配置存储，改动只在本次运行内生效。";
        ConfigPathHint.Visibility = persisted ? Visibility.Collapsed : Visibility.Visible;

        VersionText.Text = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.1";
        Refresh();
        _loading = false;
    }

    /// <inheritdoc />
    public void Refresh()
    {
        bool wasLoading = _loading;
        _loading = true;

        bool visible = _session.IsPetVisible;
        PetStateText.Text = visible
            ? "显示中：拖动小猫到屏幕边缘可吸附成灵动岛。"
            : "已隐藏：灵动岛与托盘仍在运行，可随时从这里的按钮或托盘菜单恢复。";
        PetToggleButton.Content = visible ? "隐藏小猫" : "显示小猫";

        DiagnosticsSettings diagnostics = _session.Settings.Diagnostics;

        SelectLogLevel(diagnostics.MinimumLevel);
        MaxSizeBox.Maximum = RetentionPolicy.MaxSizeValueLimit;
        MaxSizeBox.Text = diagnostics.MaxSizeValue.ToString(CultureInfo.InvariantCulture);
        RetentionBox.Maximum = RetentionPolicy.MaxRetentionValue(diagnostics.RetentionUnit);
        RetentionBox.Text = diagnostics.RetentionValue.ToString(CultureInfo.InvariantCulture);
        SelectSegment(MaxSizeUnitHost, diagnostics.MaxSizeUnit.ToString());
        SelectSegment(RetentionUnitHost, diagnostics.RetentionUnit.ToString());

        _loading = wasLoading;
    }

    /// <inheritdoc />
    public void Detach() => _session.PetVisibilityChanged -= OnPetVisibilityChanged;

    private void OnPetVisibilityChanged(object? sender, EventArgs e) => Refresh();

    private void OnPetToggleClick(object sender, RoutedEventArgs e)
    {
        _session.SetPetVisible(!_session.IsPetVisible);
        Refresh();
    }

    private void OnOpenDataDirectoryClick(object sender, RoutedEventArgs e)
        => ShowError(SettingsSession.TryOpenDirectory(PawlandPaths.SettingsDirectory));

    private void OnLogLevelChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || LogLevelBox.SelectedItem is not ComboBoxItem { Tag: string tag })
        {
            return;
        }

        if (!Enum.TryParse(tag, out LogLevel level))
        {
            return;
        }

        DiagnosticsSettings diagnostics = _session.Settings.Diagnostics;
        if (diagnostics.MinimumLevel == level)
        {
            return;
        }

        diagnostics.MinimumLevel = level;

        // 不用重启即生效：改内存里同一份日志实例的最低级别即可。
        if (_session.Composition is { } composition)
        {
            composition.Diagnostics.MinimumLevel = level;
        }

        ShowError(_session.SaveAndApply());
    }

    private void OnMaxSizeUnitChecked(object sender, RoutedEventArgs e)
    {
        if (_loading || !TryReadTag(sender, out string tag) || !Enum.TryParse(tag, out LogSizeUnit unit))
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
        if (_loading || !TryReadTag(sender, out string tag) || !Enum.TryParse(tag, out LogRetentionUnit unit))
        {
            return;
        }

        DiagnosticsSettings diagnostics = _session.Settings.Diagnostics;
        if (diagnostics.RetentionUnit == unit)
        {
            return;
        }

        // 切单位时同步收窄上限并钳位当前值（例如 3650 天切到年时立刻收敛为 100），避免界面值与实际策略脱节。
        int maxValue = RetentionPolicy.MaxRetentionValue(unit);
        diagnostics.RetentionUnit = unit;
        diagnostics.RetentionValue = Math.Clamp(diagnostics.RetentionValue, RetentionPolicy.MinValue, maxValue);
        RetentionBox.Maximum = maxValue;
        RetentionBox.Text = diagnostics.RetentionValue.ToString(CultureInfo.InvariantCulture);

        ApplyPolicyAndSave();
    }

    private void OnMaxSizeCommitted(object? sender, EventArgs e) => CommitMaxSize();

    private void OnRetentionCommitted(object? sender, EventArgs e) => CommitRetention();

    /// <summary>校验容量数值并落盘；非法或空值回填当前有效值，超大值按策略钳位后回填。</summary>
    private void CommitMaxSize()
    {
        if (_loading)
        {
            return;
        }

        DiagnosticsSettings diagnostics = _session.Settings.Diagnostics;
        int candidate = ParsePositive(MaxSizeBox.Text, diagnostics.MaxSizeValue);

        RetentionPolicy policy = new RetentionPolicy(
            candidate,
            diagnostics.MaxSizeUnit,
            diagnostics.RetentionValue,
            diagnostics.RetentionUnit).Normalized();

        MaxSizeBox.Text = policy.MaxSizeValue.ToString(CultureInfo.InvariantCulture);

        if (policy.MaxSizeValue == diagnostics.MaxSizeValue)
        {
            return;
        }

        diagnostics.MaxSizeValue = policy.MaxSizeValue;
        ApplyPolicyAndSave();
    }

    /// <summary>校验保留期限并落盘；非法或空值回填当前有效值，超大值按单位上限钳位后回填。</summary>
    private void CommitRetention()
    {
        if (_loading)
        {
            return;
        }

        DiagnosticsSettings diagnostics = _session.Settings.Diagnostics;
        int candidate = ParsePositive(RetentionBox.Text, diagnostics.RetentionValue);

        RetentionPolicy policy = new RetentionPolicy(
            diagnostics.MaxSizeValue,
            diagnostics.MaxSizeUnit,
            candidate,
            diagnostics.RetentionUnit).Normalized();

        RetentionBox.Text = policy.RetentionValue.ToString(CultureInfo.InvariantCulture);

        if (policy.RetentionValue == diagnostics.RetentionValue)
        {
            return;
        }

        diagnostics.RetentionValue = policy.RetentionValue;
        ApplyPolicyAndSave();
    }

    /// <summary>
    /// 「立即清理」：磁盘枚举与删除放到后台线程，窗口关闭或令牌取消后不再回写控件。
    /// </summary>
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
            // 窗口已关闭：不再触碰控件。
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

    /// <summary>把当前配置里的保留策略推给运行中的日志实例；赋值即按新策略清理一次。</summary>
    private void ApplyPolicyAndSave()
    {
        if (_session.Composition is { } composition)
        {
            composition.Diagnostics.Policy = _session.Settings.Diagnostics.ToRetentionPolicy();
        }

        ShowError(_session.SaveAndApply());
    }

    /// <summary>页面仍可用时才写结果：关闭后晚到的任务不再回写已销毁的控件。</summary>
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
        if (_session.IsClosed)
        {
            return;
        }

        CleanupResultText.Text = text;
    }

    private void SelectLogLevel(LogLevel level)
    {
        LogLevelBox.SelectedIndex = level switch
        {
            LogLevel.Information => 1,
            LogLevel.Warning => 2,
            LogLevel.Debug => 0,
            _ => 3,
        };
    }

    /// <summary>按 Tag 选中分段选择器里的某一项；不触发业务写入。</summary>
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
                radio.IsChecked = TryReadTag(radio, out string value)
                    && string.Equals(value, tag, StringComparison.Ordinal);
            }
        }
    }

    private static bool TryReadTag(object sender, out string tag)
    {
        tag = sender is FrameworkElement { Tag: string value } ? value : string.Empty;
        return tag.Length > 0;
    }

    /// <summary>读正整数；空值、非数字与非正数一律回退到当前有效值。</summary>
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

    // 只有失败才提示，成功不打扰；统一交由窗口顶部浮层显示，避免模态弹窗打断。
    private void ShowError(string? error)
    {
        if (!string.IsNullOrEmpty(error) && Window.GetWindow(this) is SettingsWindow window)
        {
            window.ShowHint(error.TrimEnd('。'));
        }
    }
}
