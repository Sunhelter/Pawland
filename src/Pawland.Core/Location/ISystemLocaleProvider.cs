namespace Pawland.Core.Location;

/// <summary>
/// 系统区域与显示语言的只读契约（ADR-0007），供首次自动定位选择起始接口与各外部接口的语言参数使用。
/// </summary>
/// <remarks>
/// 区域格式只决定首次自动定位的起始接口；拿到基础位置对象后，后续判断一律以位置对象自身为准。
/// </remarks>
public interface ISystemLocaleProvider
{
    /// <summary>系统区域格式的两字母代码，如 <c>CN</c>、<c>US</c>；无法判定时为空串。</summary>
    string RegionFormat { get; }

    /// <summary>区域格式是否为中国大陆（<c>CN</c>）。</summary>
    bool IsMainlandChinaRegion { get; }

    /// <summary>系统显示语言，如 <c>zh-CN</c>、<c>en-US</c>；无法判定时为 <c>en</c>。</summary>
    string DisplayLanguage { get; }

    /// <summary><c>ipwho.is</c> 的 <c>lang</c> 参数，取值限于该接口支持的语言集。</summary>
    string IpWhoisLanguage { get; }

    /// <summary>Open-Meteo 地理编码的 <c>language</c> 参数，取值限于该接口支持的语言集。</summary>
    string OpenMeteoLanguage { get; }

    /// <summary>和风天气的 <c>lang</c> 参数，取值限于该接口支持的语言集。</summary>
    string QWeatherLanguage { get; }
}
