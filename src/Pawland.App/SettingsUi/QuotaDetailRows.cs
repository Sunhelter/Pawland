using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Pawland.App.Shell;
using Pawland.Core.Capsules;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 额度明细的横向进度条构建器（ADR-0006、ADR-0007）。
/// </summary>
/// <remarks>
/// <para>单来源卡片与 Google 聚合卡片共用这一份口径：百分比窗口给「标签 · 重置时刻 + 已用比例」两行与整宽进度条，
/// 余额 / 积分窗口只给「标签 + 数值」一行。</para>
/// <para>填充与数值共用同一档语义色：已用 &lt; 80% 绿、80%–99% 黄、≥ 100% 红，不受系统强调色影响。
/// 颜色全部走资源引用，换深浅色时语义色字典整体替换，这里不需要重绘。</para>
/// </remarks>
internal static class QuotaDetailRows
{
    /// <summary>把快照里的窗口逐个画进面板，先清空面板上已有的内容。</summary>
    /// <param name="panel">承载明细行的面板。</param>
    /// <param name="snapshot">来源快照，可以为 <see langword="null"/>。</param>
    public static void Fill(Panel panel, AiQuotaSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(panel);

        panel.Children.Clear();

        if (snapshot is null)
        {
            return;
        }

        foreach (QuotaWindow window in snapshot.Windows)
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

    /// <summary>额度数值用的等宽字体：取应用资源，取不到时退回 Consolas。</summary>
    private static FontFamily MonoFont =>
        Application.Current?.TryFindResource("AppMonoFontFamily") as FontFamily ?? new FontFamily("Consolas");

    /// <summary>百分比窗口：上行是「标签 · 重置时刻」与右侧已用比例，下行是整宽的横向进度条。</summary>
    /// <param name="window">额度窗口。</param>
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

    /// <summary>数值窗口：标签 + 余额 / 积分，用于余额类来源的时段用量。</summary>
    /// <param name="window">额度窗口。</param>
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

    /// <summary>窗口标签带上分组名，避免同一来源下多个模型组的窗口互相混淆。</summary>
    /// <param name="window">额度窗口。</param>
    private static string BuildWindowLabel(QuotaWindow window)
    {
        string label = string.IsNullOrWhiteSpace(window.Label) ? "额度" : window.Label;

        return string.IsNullOrWhiteSpace(window.Group)
            ? label
            : string.Concat(window.Group, " · ", label);
    }
}
