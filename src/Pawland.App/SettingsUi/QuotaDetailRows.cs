using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Pawland.App.Capsules;
using Pawland.App.Shell;
using Pawland.Core.Capsules;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 额度明细进度条与卡片共享辅助
/// </summary>
internal static class QuotaDetailRows
{
    internal const double PausedOpacity = 0.45;

    internal const string ScriptInstallUrl = "https://greasyfork.org/zh-CN/scripts/608986";

    internal const string ExtensionGuideUrl = "https://github.com/Sunhelter/Pawland/tree/main/extension";

    internal const string BridgeDownNotice = "本地桥接服务未运行，暂时无法加入更新队列；请查看上方「浏览器同步」中的错误说明";

    private static readonly Geometry ExpandGlyphGeometry = Geometry.Parse("M1,1 L5,5 L9,1");

    private static readonly Geometry CollapseGlyphGeometry = Geometry.Parse("M1,5 L5,1 L9,5");

    private static FontFamily MonoFont =>
        Application.Current?.TryFindResource("AppMonoFontFamily") as FontFamily ?? new FontFamily("Consolas");

    /// <summary>
    /// 按快照重建额度明细行
    /// </summary>
    public static void Fill(Panel panel, AiQuotaSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(panel);

        panel.Children.Clear();

        if (snapshot is null)
        {
            return;
        }

        foreach (QuotaWindow window in snapshot.VisibleWindows())
        {
            if (window is null)
            {
                continue;
            }

            if (AiQuotaSettingsText.IsProgressWindow(window))
            {
                panel.Children.Add(BuildProgressRow(window));
                continue;
            }

            if (window.RemainingAmount is double)
            {
                panel.Children.Add(BuildValueRow(window));
            }
        }
    }

    /// <summary>
    /// 判断点击源是否位于可交互控件内部
    /// </summary>
    internal static bool IsInteractiveElement(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ButtonBase or PasswordBox or TextBox)
            {
                return true;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return false;
    }

    /// <summary>
    /// 同步卡片明细区展开与收起状态
    /// </summary>
    internal static void ApplyExpanded(
        FrameworkElement detailPanel,
        Path expandGlyph,
        Button expandButton,
        bool expanded)
    {
        detailPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        expandGlyph.Data = expanded ? CollapseGlyphGeometry : ExpandGlyphGeometry;
        expandButton.ToolTip = expanded ? "收起明细" : "展开明细";
    }

    /// <summary>
    /// 向设置窗口发送非重复状态提示
    /// </summary>
    internal static void PublishNotice(
        DependencyObject source,
        string notice,
        bool force,
        ref string? lastNotice)
    {
        if (!force && string.Equals(notice, lastNotice, StringComparison.Ordinal))
        {
            return;
        }

        if (notice.Length == 0)
        {
            lastNotice = string.Empty;
            return;
        }

        // 卡片尚未挂载到可视树时不记录，待重新挂载后弹出。
        if (!SettingsWindow.TryShowHint(source, notice))
        {
            return;
        }

        lastNotice = notice;
    }

    /// <summary>
    /// 生成桥接排队按钮文案
    /// </summary>
    internal static string FormatQueueButtonText(CapsuleCoordinator? coordinator, bool awaitingPlan)
    {
        if (!awaitingPlan)
        {
            return AiQuotaSettingsText.QueueButtonDispatched;
        }

        return AiQuotaSettingsText.FormatBridgeQueueButton(
            coordinator?.BridgeServer?.LastPlanCheckAt,
            coordinator?.BridgeServer?.ScriptPollIntervalSeconds,
            DateTimeOffset.Now);
    }

    /// <summary>
    /// 脱敏邮箱用于多账号展示区分
    /// </summary>
    internal static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            return string.Empty;
        }

        string trimmed = email.Trim();
        int at = trimmed.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == trimmed.Length - 1)
        {
            return string.Empty;
        }

        string local = trimmed[..at];
        string domain = trimmed[(at + 1)..];
        string head = local.Length <= 2 ? local[..1] : local[..2];
        return $"{head}***@{domain}";
    }

    private static Grid BuildProgressRow(QuotaWindow window)
    {
        QuotaUsageTone tone = QuotaUsage.FromRemaining(window.RemainingPercent);

        var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var caption = new TextBlock
        {
            Text = AiQuotaSettingsText.FormatWindowCaption(window, DateTimeOffset.Now),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");

        var value = new TextBlock
        {
            Text = AiQuotaSettingsText.FormatWindowValue(window),
            Margin = new Thickness(12, 0, 0, 0),
            FontFamily = MonoFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        value.SetResourceReference(TextBlock.ForegroundProperty, QuotaTonePalette.TextBrushKey(tone));
        Grid.SetColumn(value, 1);

        // 颜色与样式全部走动态资源，切换深浅色时自动刷新。
        var bar = new ProgressBar
        {
            Value = AiQuotaSettingsText.ProgressValue(window),
            Height = 8,
            Margin = new Thickness(0, 6, 0, 0),
        };
        bar.SetResourceReference(FrameworkElement.StyleProperty, "SettingsProgressStyle");
        bar.SetResourceReference(ProgressBar.ForegroundProperty, QuotaTonePalette.FillBrushKey(tone));
        bar.SetResourceReference(ProgressBar.BackgroundProperty, "ControlFillColorDefaultBrush");
        Grid.SetRow(bar, 1);
        Grid.SetColumnSpan(bar, 2);

        grid.Children.Add(caption);
        grid.Children.Add(value);
        grid.Children.Add(bar);
        return grid;
    }

    private static Grid BuildValueRow(QuotaWindow window)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var label = new TextBlock
        {
            Text = BuildWindowLabel(window),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        Grid.SetColumn(label, 0);

        var value = new TextBlock
        {
            Text = AiQuotaSettingsText.FormatWindowDetail(window, DateTimeOffset.Now),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(value, 1);

        grid.Children.Add(label);
        grid.Children.Add(value);
        return grid;
    }

    private static string BuildWindowLabel(QuotaWindow window)
    {
        string label = string.IsNullOrWhiteSpace(window.Label) ? "额度" : window.Label;

        return string.IsNullOrWhiteSpace(window.Group)
            ? label
            : string.Concat(window.Group, " · ", label);
    }
}

/// <summary>
/// 桥接排队按钮倒计时控制器
/// </summary>
internal sealed class BridgeCountdownTimer
{
    private readonly Button _button;
    private readonly Func<bool> _isClosed;
    private readonly Func<bool> _isPending;
    private readonly Func<string> _buildText;
    private readonly Action _onResolved;
    private DispatcherTimer? _timer;

    public BridgeCountdownTimer(
        Button button,
        Func<bool> isClosed,
        Func<bool> isPending,
        Func<string> buildText,
        Action onResolved)
    {
        _button = button;
        _isClosed = isClosed;
        _isPending = isPending;
        _buildText = buildText;
        _onResolved = onResolved;
    }

    public void Sync(bool active)
    {
        if (!active)
        {
            _timer?.Stop();
            return;
        }

        if (_timer is null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromSeconds(1),
            };
            _timer.Tick += OnTick;
        }

        if (!_timer.IsEnabled)
        {
            _timer.Start();
        }
    }

    public void Stop() => _timer?.Stop();

    public void Detach()
    {
        if (_timer is null)
        {
            return;
        }

        _timer.Stop();
        _timer.Tick -= OnTick;
        _timer = null;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_isClosed())
        {
            _timer?.Stop();
            return;
        }

        if (!_isPending())
        {
            _timer?.Stop();
            _onResolved();
            return;
        }

        _button.Content = _buildText();
    }
}
