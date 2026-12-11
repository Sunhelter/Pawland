using System.Globalization;

namespace Pawland.Core.Capsules;

/// <summary>
/// 展开卡片页面
/// </summary>
public enum FlyoutPage
{
    Weather = 0,
    Quota = 1,
}

/// <summary>
/// 展开卡片页面可用性与切换
/// </summary>
public static class FlyoutPager
{
    public static bool IsAvailable(FlyoutPage page, bool weatherEnabled, bool quotaEnabled)
        => page switch
        {
            FlyoutPage.Weather => weatherEnabled,
            FlyoutPage.Quota => quotaEnabled,
            _ => false,
        };

    public static int Count(bool weatherEnabled, bool quotaEnabled)
        => (weatherEnabled ? 1 : 0) + (quotaEnabled ? 1 : 0);

    // 仅两个模块同时展示时才提供切页控件。
    public static bool ShowsPager(bool weatherEnabled, bool quotaEnabled)
        => weatherEnabled && quotaEnabled;

    /// <summary>
    /// 解析当前可停留的有效页
    /// </summary>
    public static FlyoutPage? Resolve(bool weatherEnabled, bool quotaEnabled, FlyoutPage? preferred)
    {
        if (preferred is FlyoutPage page && IsAvailable(page, weatherEnabled, quotaEnabled))
        {
            return page;
        }

        if (weatherEnabled)
        {
            return FlyoutPage.Weather;
        }

        return quotaEnabled ? FlyoutPage.Quota : null;
    }

    /// <summary>
    /// 按位移方向取相邻有效页
    /// </summary>
    public static FlyoutPage? Step(FlyoutPage current, int delta, bool weatherEnabled, bool quotaEnabled)
    {
        if (delta == 0 || !ShowsPager(weatherEnabled, quotaEnabled))
        {
            return Resolve(weatherEnabled, quotaEnabled, current);
        }

        return current == FlyoutPage.Weather ? FlyoutPage.Quota : FlyoutPage.Weather;
    }

    /// <summary>
    /// 生成页码文本
    /// </summary>
    public static string FormatPageNumber(FlyoutPage page, bool weatherEnabled, bool quotaEnabled)
    {
        int total = Count(weatherEnabled, quotaEnabled);
        if (!ShowsPager(weatherEnabled, quotaEnabled) || !IsAvailable(page, weatherEnabled, quotaEnabled))
        {
            return string.Empty;
        }

        int ordinal = page == FlyoutPage.Weather ? 1 : 2;
        return string.Create(CultureInfo.InvariantCulture, $"{ordinal} / {total}");
    }
}
