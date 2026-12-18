using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using System.Windows.Threading;
using Pawland.App.Capsules;
using Pawland.App.Shell;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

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

    private const double ProgressBarHostHeight = 14.0;
    private const double PaceTickWidth = 2.0;

    private static readonly Geometry ExpandGlyphGeometry = Geometry.Parse("M1,1 L5,5 L9,1");

    private static readonly Geometry CollapseGlyphGeometry = Geometry.Parse("M1,5 L5,1 L9,5");

    internal static FontFamily MonoFont =>
        Application.Current?.TryFindResource("AppMonoFontFamily") as FontFamily ?? new FontFamily("Consolas");

    /// <summary>
    /// 按快照重建额度明细行
    /// </summary>
    public static void Fill(Panel panel, AiQuotaSnapshot? snapshot, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(panel);

        panel.Children.Clear();

        if (snapshot is null)
        {
            return;
        }

        DateTimeOffset current = now ?? DateTimeOffset.Now;
        IReadOnlyList<QuotaWindow> windows = snapshot.VisibleWindows();

        for (int index = 0; index < windows.Count; index++)
        {
            QuotaWindow? window = windows[index];
            if (window is null)
            {
                continue;
            }

            bool isLast = index == windows.Count - 1;

            if (snapshot.Provider == AiQuotaProviderKind.WorkBuddy)
            {
                if (HasWorkBuddyRatio(window))
                {
                    panel.Children.Add(BuildWorkBuddyProgressRow(window, current, isLast));
                }
                else if (window.RemainingAmount is double)
                {
                    panel.Children.Add(BuildWorkBuddyValueRow(window, current, isLast));
                }

                continue;
            }

            if (AiQuotaSettingsText.IsProgressWindow(window))
            {
                panel.Children.Add(BuildProgressRow(window, snapshot.Provider, current, isLast));
                continue;
            }

            if (window.RemainingAmount is double)
            {
                panel.Children.Add(BuildValueRow(window, current, isLast));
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

            source = GetParent(source);
        }

        return false;
    }

    /// <summary>
    /// 兼容视觉与文本内联节点的父节点回溯
    /// </summary>
    internal static DependencyObject? GetParent(DependencyObject node)
    {
        if (node is Visual or Visual3D)
        {
            DependencyObject? visualParent = VisualTreeHelper.GetParent(node);
            if (visualParent is not null)
            {
                return visualParent;
            }
        }

        return LogicalTreeHelper.GetParent(node);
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
    /// 格式化积分数值（整数带千分位，小数最多保留两位）
    /// </summary>
    internal static string FormatCreditNumber(double value)
    {
        if (!double.IsFinite(value))
        {
            return AiQuotaSettingsText.ValuePlaceholder;
        }

        double rounded = Math.Round(value, 2, MidpointRounding.AwayFromZero);
        return rounded == Math.Truncate(rounded)
            ? rounded.ToString("N0", CultureInfo.InvariantCulture)
            : rounded.ToString("#,##0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 创建带动态主题资源的语义徽章容器
    /// </summary>
    internal static Border CreateBadge(
        string text,
        string backgroundKey,
        string borderKey,
        string foregroundKey,
        FontWeight? fontWeight = null,
        double fontSize = 11,
        double cornerRadius = 4)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = fontWeight ?? FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, foregroundKey);

        var border = new Border
        {
            Padding = new Thickness(6, 1, 6, 1),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(cornerRadius),
            VerticalAlignment = VerticalAlignment.Center,
            Child = label,
        };
        border.SetResourceReference(Border.BackgroundProperty, backgroundKey);
        border.SetResourceReference(Border.BorderBrushProperty, borderKey);
        return border;
    }

    /// <summary>
    /// 解析设置页展示用的账号标识（优先备注，否则展示真实邮箱）
    /// </summary>
    internal static string ResolveDisplayAccountLabel(
        AiQuotaSettings quota,
        QuotaEntryKey key,
        out string? fullEmail)
    {
        ArgumentNullException.ThrowIfNull(quota);

        QuotaAccountConfig? account = quota.FindAccountForEntry(key);
        fullEmail = string.IsNullOrWhiteSpace(account?.GoogleEmail)
            ? null
            : account.GoogleEmail.Trim();

        string explicitLabel = quota.GetAccountLabel(key);
        if (explicitLabel.Length > 0)
        {
            return explicitLabel;
        }

        if (fullEmail is not null)
        {
            return fullEmail;
        }

        QuotaAccountFamily family = AiQuotaSettings.FamilyOf(key.Provider);
        IReadOnlyList<QuotaAccountConfig> peers = quota.GetAccounts(family);
        if (peers.Count <= 1)
        {
            return string.Empty;
        }

        string normalizedId = QuotaEntryKey.NormalizeAccountId(key.AccountId);
        for (int index = 0; index < peers.Count; index++)
        {
            if (string.Equals(QuotaEntryKey.NormalizeAccountId(peers[index].Id), normalizedId, StringComparison.Ordinal))
            {
                return family == QuotaAccountFamily.Google && peers[index].GoogleAuthUser is int authUser
                    ? string.Create(CultureInfo.InvariantCulture, $"登录顺序 {authUser + 1}")
                    : string.Create(CultureInfo.InvariantCulture, $"账号 {index + 1}");
            }
        }

        return string.Empty;
    }

    private static bool HasWorkBuddyRatio(QuotaWindow window)
        => window.RemainingAmount is double remaining
            && double.IsFinite(remaining)
            && window.TotalAmount is double total
            && double.IsFinite(total)
            && total > 0.0
            && window.RemainingPercent is double percent
            && double.IsFinite(percent);

    private static Grid BuildProgressRow(
        QuotaWindow window,
        AiQuotaProviderKind provider,
        DateTimeOffset now,
        bool isLast)
    {
        QuotaUsageTone tone = QuotaUsage.FromRemaining(window.RemainingPercent);
        double? elapsedPercent = QuotaCyclePace.ElapsedPercent(window, now);

        var grid = new Grid { Margin = new Thickness(0, 0, 0, isLast ? 0 : 12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerLeft = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var title = new TextBlock
        {
            Text = FormatProgressWindowTitle(window, provider),
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        headerLeft.Children.Add(title);

        string detailText = BuildProgressDetailText(window, provider, now);
        if (detailText.Length > 0)
        {
            var detail = new TextBlock
            {
                Text = detailText,
                Margin = new Thickness(8, 0, 0, 0),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
            };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            headerLeft.Children.Add(detail);
        }

        if (ResolveWindowBadge(window, provider, now) is QuotaPaceBadge badge)
        {
            Border badgeBorder = CreateBadge(
                badge.Text,
                QuotaTonePalette.PaceBadgeBackgroundBrushKey(badge.Level),
                QuotaTonePalette.PaceBadgeBorderBrushKey(badge.Level),
                QuotaTonePalette.PaceBadgeTextBrushKey(badge.Level),
                fontWeight: badge.Level is QuotaPaceLevel.Fast or QuotaPaceLevel.Exhausted or QuotaPaceLevel.Relaxed
                    ? FontWeights.Medium
                    : FontWeights.Normal,
                fontSize: 10,
                cornerRadius: 3);
            badgeBorder.Margin = new Thickness(8, 0, 0, 0);
            headerLeft.Children.Add(badgeBorder);
        }

        var value = new TextBlock
        {
            Text = AiQuotaSettingsText.FormatWindowValue(window),
            Margin = new Thickness(12, 0, 0, 0),
            FontFamily = MonoFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        value.SetResourceReference(TextBlock.ForegroundProperty, QuotaTonePalette.TextBrushKey(tone));
        Grid.SetColumn(value, 1);

        Grid barHost = BuildProgressBarWithTick(
            AiQuotaSettingsText.ProgressValue(window),
            QuotaTonePalette.FillBrushKey(tone),
            elapsedPercent);
        barHost.Margin = new Thickness(0, 4, 0, 0);
        Grid.SetRow(barHost, 1);
        Grid.SetColumnSpan(barHost, 2);

        grid.Children.Add(headerLeft);
        grid.Children.Add(value);
        grid.Children.Add(barHost);
        return grid;
    }

    private static Grid BuildWorkBuddyProgressRow(QuotaWindow window, DateTimeOffset now, bool isLast)
    {
        bool isExpiring = string.Equals(window.Label, WorkBuddyQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal);
        double remaining = Math.Max(0.0, window.RemainingAmount!.Value);
        double total = window.TotalAmount!.Value;
        double remainingPercent = Math.Clamp(window.RemainingPercent!.Value, 0.0, 100.0);
        int roundedPercent = (int)Math.Round(remainingPercent, MidpointRounding.AwayFromZero);

        string fillBrushKey = isExpiring ? "QuotaToneCautionBrush" : QuotaTonePalette.InfoFillBrushKey;
        string valueBrushKey = isExpiring ? "QuotaToneCautionTextBrush" : QuotaTonePalette.InfoTextBrushKey;

        var grid = new Grid { Margin = new Thickness(0, 0, 0, isLast ? 0 : 12) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerLeft = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var title = new TextBlock
        {
            Text = BuildWindowLabel(window),
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        headerLeft.Children.Add(title);

        if (isExpiring)
        {
            string expiryDetail = AiQuotaSettingsText.FormatWindowElapsedDetail(window, now);
            if (expiryDetail.Length > 0)
            {
                var detail = new TextBlock
                {
                    Text = expiryDetail,
                    Margin = new Thickness(8, 0, 0, 0),
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                    Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
                };
                detail.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
                headerLeft.Children.Add(detail);
            }

            if (remaining > 0.0)
            {
                Border badge = CreateBadge(
                    "即将到期",
                    "QuotaBadgeCautionBackgroundBrush",
                    "QuotaBadgeCautionBorderBrush",
                    "QuotaToneCautionTextBrush",
                    FontWeights.Medium,
                    fontSize: 10,
                    cornerRadius: 3);
                badge.Margin = new Thickness(8, 0, 0, 0);
                headerLeft.Children.Add(badge);
            }
        }
        else
        {
            var subtitle = new TextBlock
            {
                Text = "总可用额度进度",
                Margin = new Thickness(8, 0, 0, 0),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            };
            subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            headerLeft.Children.Add(subtitle);
        }

        var valueBlock = new TextBlock
        {
            Margin = new Thickness(12, 0, 0, 0),
            FontFamily = MonoFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };

        var primaryRun = new Run(FormatCreditNumber(remaining))
        {
            FontWeight = FontWeights.SemiBold,
        };
        primaryRun.SetResourceReference(TextElement.ForegroundProperty, valueBrushKey);

        var secondaryRun = new Run(string.Create(
            CultureInfo.InvariantCulture,
            $" / {FormatCreditNumber(total)} 积分 ({roundedPercent}%)"))
        {
            FontSize = 11,
        };
        secondaryRun.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorSecondaryBrush");

        valueBlock.Inlines.Add(primaryRun);
        valueBlock.Inlines.Add(secondaryRun);
        Grid.SetColumn(valueBlock, 1);

        Grid barHost = BuildProgressBarWithTick(remainingPercent, fillBrushKey, elapsedPercent: null);
        barHost.Margin = new Thickness(0, 4, 0, 0);
        Grid.SetRow(barHost, 1);
        Grid.SetColumnSpan(barHost, 2);

        grid.Children.Add(headerLeft);
        grid.Children.Add(valueBlock);
        grid.Children.Add(barHost);
        return grid;
    }

    private static Grid BuildWorkBuddyValueRow(QuotaWindow window, DateTimeOffset now, bool isLast)
    {
        double remaining = Math.Max(0.0, window.RemainingAmount!.Value);
        string amountText = string.Concat(FormatCreditNumber(remaining), " 积分");
        string expiry = AiQuotaSettingsText.FormatWindowElapsedDetail(window, now);
        string detailText = expiry.Length > 0 ? string.Concat(amountText, " · ", expiry) : amountText;

        var grid = new Grid { Margin = new Thickness(0, 0, 0, isLast ? 0 : 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = BuildWindowLabel(window),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        var value = new TextBlock
        {
            Text = detailText,
            Margin = new Thickness(12, 0, 0, 0),
            FontFamily = MonoFont,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        Grid.SetColumn(value, 1);

        grid.Children.Add(label);
        grid.Children.Add(value);
        return grid;
    }

    private static Grid BuildValueRow(QuotaWindow window, DateTimeOffset now, bool isLast)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, isLast ? 0 : 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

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
            Text = AiQuotaSettingsText.FormatWindowDetail(window, now),
            Margin = new Thickness(12, 0, 0, 0),
            FontFamily = MonoFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        value.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        Grid.SetColumn(value, 1);

        grid.Children.Add(label);
        grid.Children.Add(value);
        return grid;
    }

    private static Grid BuildProgressBarWithTick(double progressValue, string fillBrushKey, double? elapsedPercent)
    {
        var host = new Grid
        {
            Height = ProgressBarHostHeight,
            ClipToBounds = false,
        };

        // 颜色与样式全部走动态资源，切换深浅色时自动刷新。
        var bar = new ProgressBar
        {
            Value = Math.Clamp(double.IsFinite(progressValue) ? progressValue : 0.0, 0.0, 100.0),
            Height = 8,
            VerticalAlignment = VerticalAlignment.Center,
        };
        bar.SetResourceReference(FrameworkElement.StyleProperty, "SettingsProgressStyle");
        bar.SetResourceReference(ProgressBar.ForegroundProperty, fillBrushKey);
        bar.SetResourceReference(ProgressBar.BackgroundProperty, "ControlFillColorDefaultBrush");
        host.Children.Add(bar);

        if (elapsedPercent is double pace && double.IsFinite(pace))
        {
            double clampedPace = Math.Clamp(pace, 0.0, 100.0);
            int roundedPace = (int)Math.Round(clampedPace, MidpointRounding.AwayFromZero);

            var tick = new Border
            {
                Width = PaceTickWidth,
                Height = ProgressBarHostHeight,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(1),
                ToolTip = string.Create(CultureInfo.InvariantCulture, $"时间进度 {roundedPace}%"),
            };
            tick.SetResourceReference(Border.BackgroundProperty, "QuotaPaceTickBrush");
            host.Children.Add(tick);

            // 仅在布局尺寸变化时定位刻度线，静止时零 CPU 消耗。
            host.SizeChanged += (_, e) => UpdateTickPosition(tick, e.NewSize.Width, clampedPace);
        }

        return host;
    }

    private static void UpdateTickPosition(Border tick, double containerWidth, double clampedPace)
    {
        if (!double.IsFinite(containerWidth) || containerWidth <= PaceTickWidth)
        {
            tick.Margin = new Thickness(0);
            return;
        }

        double maxLeft = containerWidth - PaceTickWidth;
        double left = Math.Clamp((clampedPace / 100.0 * containerWidth) - (PaceTickWidth / 2.0), 0.0, maxLeft);
        tick.Margin = new Thickness(left, 0, 0, 0);
    }

    private static string FormatProgressWindowTitle(QuotaWindow window, AiQuotaProviderKind provider)
    {
        string title = AiQuotaSettingsText.FormatWindowTitle(window);
        return provider == AiQuotaProviderKind.StitchWeb
            && string.Equals(title, StitchWebQuotaProvider.DailyCreditsLabel, StringComparison.Ordinal)
                ? "每日积分额度"
                : title;
    }

    private static string BuildProgressDetailText(
        QuotaWindow window,
        AiQuotaProviderKind provider,
        DateTimeOffset now)
    {
        var parts = new List<string>(2);

        if (provider == AiQuotaProviderKind.StitchWeb
            && window.UsedAmount is double used
            && double.IsFinite(used)
            && window.TotalAmount is double total
            && double.IsFinite(total)
            && total > 0.0)
        {
            parts.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"已用 {FormatCreditNumber(used)} / {FormatCreditNumber(total)} 积分"));
        }

        string elapsed = AiQuotaSettingsText.FormatWindowElapsedDetail(window, now);
        if (elapsed.Length > 0)
        {
            parts.Add(elapsed);
        }

        return string.Join(" · ", parts);
    }

    private static QuotaPaceBadge? ResolveWindowBadge(
        QuotaWindow window,
        AiQuotaProviderKind provider,
        DateTimeOffset now)
    {
        if (AiQuotaSettingsText.FormatWindowPaceBadge(window, now) is QuotaPaceBadge paceBadge)
        {
            return paceBadge;
        }

        if (provider == AiQuotaProviderKind.StitchWeb
            && window.RemainingAmount is double remaining
            && double.IsFinite(remaining)
            && window.TotalAmount is double total
            && double.IsFinite(total)
            && total > 0.0)
        {
            string remainingText = FormatCreditNumber(Math.Max(0.0, remaining));
            QuotaUsageTone tone = QuotaUsage.FromRemaining(window.RemainingPercent);
            return tone switch
            {
                QuotaUsageTone.Critical => new QuotaPaceBadge("今日积分已用尽", QuotaPaceLevel.Exhausted),
                QuotaUsageTone.Caution => new QuotaPaceBadge($"剩余 {remainingText} 积分", QuotaPaceLevel.Fast),
                _ => new QuotaPaceBadge($"积分充足 · 剩余 {remainingText}", QuotaPaceLevel.Relaxed),
            };
        }

        return null;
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
