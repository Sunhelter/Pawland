using System.Globalization;
using System.Windows;
using System.Windows.Automation;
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
        bool isBalance = CapsuleSummary.IsBalanceProvider(snapshot.Provider);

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
                if (HasCreditRatio(window))
                {
                    panel.Children.Add(BuildWorkBuddyProgressRow(window, current, isLast));
                }
                else if (window.RemainingAmount is double)
                {
                    panel.Children.Add(BuildWorkBuddyValueRow(window, current, isLast));
                }

                continue;
            }

            if (isBalance)
            {
                if (HasCreditRatio(window))
                {
                    panel.Children.Add(BuildBalanceCreditProgressRow(window, current, isLast));
                }
                else if (window.RemainingAmount is double || window.UsedAmount is double)
                {
                    panel.Children.Add(BuildValueRow(window, isBalanceProvider: true, current, isLast));
                }

                continue;
            }

            if (AiQuotaSettingsText.IsProgressWindow(window))
            {
                panel.Children.Add(BuildProgressRow(window, snapshot.Provider, current, isLast));
                continue;
            }

            if (window.RemainingAmount is double || window.UsedAmount is double)
            {
                panel.Children.Add(BuildValueRow(window, isBalanceProvider: false, current, isLast));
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
        string label = expanded ? "收起明细" : "展开明细";
        expandButton.ToolTip = label;
        AutomationProperties.SetName(expandButton, label);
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

    /// <summary>
    /// 格式化重置或过期短标签
    /// </summary>
    internal static string FormatResetOrExpiryCompact(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        string point = AiQuotaSettingsText.FormatWindowElapsedDetail(window, now);
        return point.Length > 0 ? point : FormatWindowCountdown(window, now);
    }

    /// <summary>
    /// 格式化重置或过期完整明细文本
    /// </summary>
    internal static string FormatResetOrExpiryDetail(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        string countdown = FormatWindowCountdown(window, now);
        string point = AiQuotaSettingsText.FormatWindowElapsedDetail(window, now);

        if (countdown.Length > 0 && point.Length > 0 && !string.Equals(countdown, point, StringComparison.Ordinal))
        {
            return string.Concat(countdown, " · ", point);
        }

        return countdown.Length > 0 ? countdown : point;
    }

    /// <summary>
    /// 格式化带过期语义替换的倒计时文本
    /// </summary>
    internal static string FormatWindowCountdown(QuotaWindow window, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(window);

        string countdown = QuotaResetFormatter.FormatCountdown(window, now);
        if (countdown.Length > 0
            && IsExpiryWindowLabel(window.Label)
            && countdown.EndsWith(QuotaResetFormatter.Suffix, StringComparison.Ordinal))
        {
            return string.Concat(countdown[..^QuotaResetFormatter.Suffix.Length], "后过期");
        }

        return countdown;
    }

    private static bool IsExpiryWindowLabel(string? label)
        => string.Equals(label, WorkBuddyQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal)
            || string.Equals(label, AiStudioBillingWebQuotaProvider.AvailableBalanceLabel, StringComparison.Ordinal)
            || string.Equals(label, AiStudioBillingWebQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal)
            || string.Equals(label, AiStudioBillingWebQuotaProvider.OtherCreditsLabel, StringComparison.Ordinal);

    private static bool HasCreditRatio(QuotaWindow window)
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
        double usedPercent = QuotaUsage.FillPercent(window.RemainingPercent);
        int roundedUsed = (int)Math.Round(usedPercent, MidpointRounding.AwayFromZero);
        QuotaUsageTone tone = QuotaUsage.FromUsed(usedPercent);

        return BuildCreditProgressRow(
            titleText: BuildWindowLabel(window),
            subtitleText: isExpiring ? AiQuotaSettingsText.FormatWindowElapsedDetail(window, now) : "总可用额度进度",
            showExpiringBadge: isExpiring && remaining > 0.0,
            primaryValueText: string.Concat("剩余 ", FormatCreditNumber(remaining)),
            secondaryValueText: string.Create(CultureInfo.InvariantCulture, $" / {FormatCreditNumber(total)} 积分 · 已用 {roundedUsed}%"),
            usedPercent: usedPercent,
            fillBrushKey: isExpiring ? "QuotaToneCautionBrush" : QuotaTonePalette.FillBrushKey(tone),
            valueBrushKey: isExpiring ? "QuotaToneCautionTextBrush" : QuotaTonePalette.TextBrushKey(tone),
            isLast: isLast);
    }

    private static Grid BuildBalanceCreditProgressRow(QuotaWindow window, DateTimeOffset now, bool isLast)
    {
        bool isExpiring = string.Equals(window.Label, AiStudioBillingWebQuotaProvider.ExpiringSoonLabel, StringComparison.Ordinal);
        double total = window.TotalAmount!.Value;
        double usedPercent = QuotaUsage.FillPercent(window.RemainingPercent);
        int roundedUsed = (int)Math.Round(usedPercent, MidpointRounding.AwayFromZero);
        QuotaUsageTone tone = QuotaUsage.FromUsed(usedPercent);

        return BuildCreditProgressRow(
            titleText: BuildWindowLabel(window),
            subtitleText: FormatResetOrExpiryDetail(window, now),
            showExpiringBadge: isExpiring && window.RemainingAmount > 0.0,
            primaryValueText: string.Concat("剩余 ", AiQuotaSettingsText.FormatWindowValue(window, isBalanceProvider: true)),
            secondaryValueText: string.Create(
                CultureInfo.InvariantCulture,
                $" / {CapsuleSummary.FormatAmount(total, window.Unit)} · 已用 {roundedUsed}%"),
            usedPercent: usedPercent,
            fillBrushKey: isExpiring ? "QuotaToneCautionBrush" : QuotaTonePalette.FillBrushKey(tone),
            valueBrushKey: isExpiring ? "QuotaToneCautionTextBrush" : QuotaTonePalette.TextBrushKey(tone),
            isLast: isLast);
    }

    private static Grid BuildCreditProgressRow(
        string titleText,
        string subtitleText,
        bool showExpiringBadge,
        string primaryValueText,
        string secondaryValueText,
        double usedPercent,
        string fillBrushKey,
        string valueBrushKey,
        bool isLast)
    {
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
            Text = titleText,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            VerticalAlignment = VerticalAlignment.Center,
        };
        title.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorPrimaryBrush");
        headerLeft.Children.Add(title);

        if (subtitleText.Length > 0)
        {
            var detail = new TextBlock
            {
                Text = subtitleText,
                Margin = new Thickness(8, 0, 0, 0),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
                Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
            };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            headerLeft.Children.Add(detail);
        }

        if (showExpiringBadge)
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

        var valueBlock = new TextBlock
        {
            Margin = new Thickness(12, 0, 0, 0),
            FontFamily = MonoFont,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };

        var primaryRun = new Run(primaryValueText)
        {
            FontWeight = FontWeights.SemiBold,
        };
        primaryRun.SetResourceReference(TextElement.ForegroundProperty, valueBrushKey);

        var secondaryRun = new Run(secondaryValueText)
        {
            FontSize = 11,
        };
        secondaryRun.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorSecondaryBrush");

        valueBlock.Inlines.Add(primaryRun);
        valueBlock.Inlines.Add(secondaryRun);
        Grid.SetColumn(valueBlock, 1);

        Grid barHost = BuildProgressBarWithTick(usedPercent, fillBrushKey, elapsedPercent: null);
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

    private static Grid BuildValueRow(
        QuotaWindow window,
        bool isBalanceProvider,
        DateTimeOffset now,
        bool isLast)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, isLast ? 0 : 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string subtitleText = !string.IsNullOrWhiteSpace(window.ResetInText)
            ? window.ResetInText.Trim()
            : isBalanceProvider
                ? FormatResetOrExpiryDetail(window, now)
                : string.Empty;

        var label = new TextBlock
        {
            Text = BuildWindowLabel(window),
            FontSize = 12,
            FontWeight = subtitleText.Length > 0 ? FontWeights.Medium : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        label.SetResourceReference(
            TextBlock.ForegroundProperty,
            subtitleText.Length > 0 ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");

        if (subtitleText.Length > 0)
        {
            var leftStack = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
            };
            leftStack.Children.Add(label);

            var subtitle = new TextBlock
            {
                Text = subtitleText,
                Margin = new Thickness(0, 2, 0, 0),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
            };
            subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
            leftStack.Children.Add(subtitle);
            Grid.SetColumn(leftStack, 0);
            grid.Children.Add(leftStack);
        }
        else
        {
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);
        }

        string valueText = isBalanceProvider
            ? AiQuotaSettingsText.FormatWindowValue(window, isBalanceProvider: true)
            : AiQuotaSettingsText.FormatWindowDetail(window, now);

        bool isSpendMetric = isBalanceProvider && window.RemainingAmount is null && window.UsedAmount is double;
        var value = new TextBlock
        {
            Text = valueText,
            Margin = new Thickness(12, 0, 0, 0),
            FontFamily = MonoFont,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
            Typography = { NumeralAlignment = FontNumeralAlignment.Tabular },
        };
        value.SetResourceReference(
            TextBlock.ForegroundProperty,
            isSpendMetric ? "TextFillColorPrimaryBrush" : "AccentTextFillColorPrimaryBrush");
        Grid.SetColumn(value, 1);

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
