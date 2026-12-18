using System.Windows;
using System.Windows.Media;
using Pawland.Core.Capsules;

namespace Pawland.App.Shell;

/// <summary>
/// 额度语义色
/// </summary>
internal static class QuotaTonePalette
{
    private const string LightSource = "pack://application:,,,/Pawland;component/Shell/QuotaTonePalette.Light.xaml";
    private const string DarkSource = "pack://application:,,,/Pawland;component/Shell/QuotaTonePalette.Dark.xaml";

    /// <summary>
    /// 浅色与深色调色板已互换
    /// </summary>
    internal static event EventHandler? Changed;

    internal static void Apply(bool dark)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        string wantedFile = dark ? "QuotaTonePalette.Dark.xaml" : "QuotaTonePalette.Light.xaml";
        string wanted = dark ? DarkSource : LightSource;
        ResourceDictionary? existing = FindPalette(app.Resources);

        // 换字典会触发全窗口重绘。
        if (existing?.Source?.OriginalString.EndsWith(wantedFile, StringComparison.OrdinalIgnoreCase) == true)
        {
            return;
        }

        var replacement = new ResourceDictionary { Source = new Uri(wanted, UriKind.Absolute) };

        if (existing is null)
        {
            app.Resources.MergedDictionaries.Add(replacement);
        }
        else
        {
            int index = app.Resources.MergedDictionaries.IndexOf(existing);
            app.Resources.MergedDictionaries[index] = replacement;
        }

        InvalidateSelfDrawnVisuals();
        Changed?.Invoke(null, EventArgs.Empty);
    }

    internal const string InfoFillBrushKey = "QuotaToneInfoBrush";
    internal const string InfoTextBrushKey = "QuotaToneInfoTextBrush";
    internal const string InfoBadgeBackgroundBrushKey = "QuotaBadgeInfoBackgroundBrush";
    internal const string InfoBadgeBorderBrushKey = "QuotaBadgeInfoBorderBrush";
    internal const string NeutralBadgeBackgroundBrushKey = "QuotaBadgeNeutralBackgroundBrush";
    internal const string NeutralBadgeBorderBrushKey = "QuotaBadgeNeutralBorderBrush";
    internal const string NeutralBadgeTextBrushKey = "TextFillColorSecondaryBrush";

    // 浅底黄色需更深色值，文本与填充各一份键表。
    internal static string TextBrushKey(QuotaUsageTone tone) => tone switch
    {
        QuotaUsageTone.Caution => "QuotaToneCautionTextBrush",
        QuotaUsageTone.Critical => "QuotaToneCriticalBrush",
        _ => "QuotaToneSuccessBrush",
    };

    internal static string FillBrushKey(QuotaUsageTone tone) => tone switch
    {
        QuotaUsageTone.Caution => "QuotaToneCautionBrush",
        QuotaUsageTone.Critical => "QuotaToneCriticalBrush",
        _ => "QuotaToneSuccessBrush",
    };

    internal static string BadgeBackgroundBrushKey(QuotaUsageTone tone) => tone switch
    {
        QuotaUsageTone.Caution => "QuotaBadgeCautionBackgroundBrush",
        QuotaUsageTone.Critical => "QuotaBadgeCriticalBackgroundBrush",
        _ => "QuotaBadgeSuccessBackgroundBrush",
    };

    internal static string BadgeBorderBrushKey(QuotaUsageTone tone) => tone switch
    {
        QuotaUsageTone.Caution => "QuotaBadgeCautionBorderBrush",
        QuotaUsageTone.Critical => "QuotaBadgeCriticalBorderBrush",
        _ => "QuotaBadgeSuccessBorderBrush",
    };

    internal static string PaceBadgeTextBrushKey(QuotaPaceLevel level) => level switch
    {
        QuotaPaceLevel.Exhausted => "QuotaToneCriticalBrush",
        QuotaPaceLevel.Fast => "QuotaToneCautionTextBrush",
        QuotaPaceLevel.Relaxed => "QuotaToneSuccessBrush",
        _ => NeutralBadgeTextBrushKey,
    };

    internal static string PaceBadgeBackgroundBrushKey(QuotaPaceLevel level) => level switch
    {
        QuotaPaceLevel.Exhausted => "QuotaBadgeCriticalBackgroundBrush",
        QuotaPaceLevel.Fast => "QuotaBadgeCautionBackgroundBrush",
        QuotaPaceLevel.Relaxed => "QuotaBadgeSuccessBackgroundBrush",
        _ => NeutralBadgeBackgroundBrushKey,
    };

    internal static string PaceBadgeBorderBrushKey(QuotaPaceLevel level) => level switch
    {
        QuotaPaceLevel.Exhausted => "QuotaBadgeCriticalBorderBrush",
        QuotaPaceLevel.Fast => "QuotaBadgeCautionBorderBrush",
        QuotaPaceLevel.Relaxed => "QuotaBadgeSuccessBorderBrush",
        _ => NeutralBadgeBorderBrushKey,
    };

    private static ResourceDictionary? FindPalette(ResourceDictionary root)
    {
        foreach (ResourceDictionary dictionary in root.MergedDictionaries)
        {
            string? source = dictionary.Source?.OriginalString;
            if (source is not null && source.Contains("QuotaTonePalette.", StringComparison.OrdinalIgnoreCase))
            {
                return dictionary;
            }
        }

        return null;
    }

    // 资源替换不会让自绘元素失效，逐个窗口刷新（含隐藏待命窗口）。
    private static void InvalidateSelfDrawnVisuals()
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        foreach (Window window in app.Windows)
        {
            Invalidate(window);
        }
    }

    private static void Invalidate(DependencyObject node)
    {
        if (node is DualRingGauge gauge)
        {
            gauge.InvalidateVisual();
        }

        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++)
        {
            Invalidate(VisualTreeHelper.GetChild(node, i));
        }
    }
}
