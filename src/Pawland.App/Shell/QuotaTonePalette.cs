using System.Windows;
using System.Windows.Media;
using Pawland.Core.Capsules;

namespace Pawland.App.Shell;

/// <summary>
/// 额度三档语义色的深浅色切换（ADR-0006）。
/// </summary>
/// <remarks>
/// <para>WPF 没有 WinUI 那套 <c>ThemeDictionaries</c>，因此把两套画刷放成两个资源字典，
/// 按系统深浅色换掉合并进来的那一份；界面里的 <c>DynamicResource</c> 引用会自动跟着更新。</para>
/// <para>换字典后要主动让 <see cref="DualRingGauge"/> 这类自绘元素重画一次：
/// 它渲染时读画刷，不会因为资源替换而自动失效。</para>
/// </remarks>
internal static class QuotaTonePalette
{
    private const string LightSource = "pack://application:,,,/Pawland;component/Shell/QuotaTonePalette.Light.xaml";
    private const string DarkSource = "pack://application:,,,/Pawland;component/Shell/QuotaTonePalette.Dark.xaml";

    /// <summary>按当前系统深浅色重新装载语义色字典。</summary>
    internal static void SyncWithSystem() => Apply(dark: WindowMaterial.IsDarkMode());

    /// <summary>装载指定模式下的语义色字典，重复调用无副作用。</summary>
    /// <param name="dark">为 <see langword="true"/> 时装载深色色值。</param>
    internal static void Apply(bool dark)
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        string wantedFile = dark ? "QuotaTonePalette.Dark.xaml" : "QuotaTonePalette.Light.xaml";
        string wanted = dark ? DarkSource : LightSource;
        ResourceDictionary? existing = FindPalette(app.Resources);

        // 已经在目标色板上就不必再换：换字典会触发一次全窗口重绘。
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
    }

    /// <summary>按档位取数值文本的画刷资源键：黄色在浅底上要换更深的色值才够对比度。</summary>
    /// <param name="tone">额度档位。</param>
    /// <returns>三档语义色之一的资源键。</returns>
    internal static string TextBrushKey(QuotaUsageTone tone) => tone switch
    {
        QuotaUsageTone.Caution => "QuotaToneCautionTextBrush",
        QuotaUsageTone.Critical => "QuotaToneCriticalBrush",
        _ => "QuotaToneSuccessBrush",
    };

    /// <summary>按档位取进度条与圆弧的画刷资源键。</summary>
    /// <param name="tone">额度档位。</param>
    /// <returns>三档语义色之一的资源键。</returns>
    internal static string FillBrushKey(QuotaUsageTone tone) => tone switch
    {
        QuotaUsageTone.Caution => "QuotaToneCautionBrush",
        QuotaUsageTone.Critical => "QuotaToneCriticalBrush",
        _ => "QuotaToneSuccessBrush",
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

    /// <summary>资源替换不会让自绘元素自动重绘，这里让已打开的窗口各刷一次。</summary>
    private static void InvalidateSelfDrawnVisuals()
    {
        foreach (Window window in Application.Current.Windows)
        {
            if (window.IsVisible)
            {
                Invalidate(window);
            }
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
