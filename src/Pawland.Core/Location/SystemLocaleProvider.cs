using System.Globalization;

namespace Pawland.Core.Location;

/// <summary>
/// 从 .NET 的区域格式与显示语言读取系统信号（ADR-0007）。不读取与 Microsoft Store 绑定的
/// Windows GeoID，也不引入任何 <c>Pawland.Native</c> 互操作。
/// </summary>
/// <remarks>
/// <para>区域格式取自 <see cref="RegionInfo.CurrentRegion"/>（等价于 <see cref="CultureInfo.CurrentCulture"/> 的区域），
/// 显示语言取自 <see cref="CultureInfo.CurrentUICulture"/>。</para>
/// <para>各接口的语言参数按各自支持的语言集安全映射：不支持的语言统一回退 <c>en</c>，
/// 避免把未经支持的语言标识透传给外部接口。</para>
/// </remarks>
public sealed class SystemLocaleProvider : ISystemLocaleProvider
{
    /// <summary>中国大陆的区域格式代码。</summary>
    public const string MainlandRegionFormat = "CN";

    /// <summary>语言无法映射时的回退值。</summary>
    public const string FallbackLanguage = "en";

    /// <summary><c>ipwho.is</c> 支持的 <c>lang</c> 取值。</summary>
    private static readonly HashSet<string> IpWhoisLanguages =
        new(StringComparer.OrdinalIgnoreCase) { "en", "ja", "de", "fr", "es", "ru" };

    /// <summary>Open-Meteo 地理编码支持的 <c>language</c> 取值。</summary>
    private static readonly HashSet<string> OpenMeteoLanguages =
        new(StringComparer.OrdinalIgnoreCase) { "en", "de", "fr", "es", "it", "pt", "ru", "tr", "hi", "ja", "zh" };

    /// <summary>和风天气支持的 <c>lang</c> 取值。</summary>
    private static readonly HashSet<string> QWeatherLanguages =
        new(StringComparer.OrdinalIgnoreCase) { "zh", "en", "ja", "de", "fr", "es", "ru", "pt", "hi", "th", "ar" };

    /// <summary>构造系统区域与语言读取器，默认读取当前进程的区域与显示语言设置。</summary>
    /// <param name="culture">区域格式所用的区域，默认 <see cref="CultureInfo.CurrentCulture"/>。</param>
    /// <param name="uiCulture">显示语言，默认 <see cref="CultureInfo.CurrentUICulture"/>。</param>
    public SystemLocaleProvider(CultureInfo? culture = null, CultureInfo? uiCulture = null)
    {
        CultureInfo resolvedCulture = culture ?? CultureInfo.CurrentCulture;
        CultureInfo resolvedUiCulture = uiCulture ?? CultureInfo.CurrentUICulture;

        RegionFormat = ResolveRegionFormat(culture);
        DisplayLanguage = ResolveDisplayLanguage(resolvedUiCulture);

        string language = resolvedUiCulture.TwoLetterISOLanguageName.ToLowerInvariant();
        IpWhoisLanguage = ResolveIpWhoisLanguage(language);
        OpenMeteoLanguage = OpenMeteoLanguages.Contains(language) ? language : FallbackLanguage;
        QWeatherLanguage = QWeatherLanguages.Contains(language) ? language : FallbackLanguage;
    }

    /// <inheritdoc />
    public string RegionFormat { get; }

    /// <inheritdoc />
    public bool IsMainlandChinaRegion => string.Equals(RegionFormat, MainlandRegionFormat, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public string DisplayLanguage { get; }

    /// <inheritdoc />
    public string IpWhoisLanguage { get; }

    /// <inheritdoc />
    public string OpenMeteoLanguage { get; }

    /// <inheritdoc />
    public string QWeatherLanguage { get; }

    /// <summary>读取区域格式的两字母代码。</summary>
    /// <param name="culture">显式指定的区域；为 <see langword="null"/> 时读取当前区域。</param>
    /// <returns>两字母代码；区域不可判定时返回空串。</returns>
    private static string ResolveRegionFormat(CultureInfo? culture)
    {
        try
        {
            RegionInfo region = culture is null ? RegionInfo.CurrentRegion : new RegionInfo(culture.Name);
            return region.TwoLetterISORegionName;
        }
        catch (ArgumentException)
        {
            // 固定区域性（Invariant）与中性区域名没有对应的区域信息。
            return string.Empty;
        }
    }

    /// <summary>读取显示语言。</summary>
    /// <param name="uiCulture">显示语言。</param>
    /// <returns>完整的区域性名称；缺失时回退两字母语言或 <c>en</c>。</returns>
    private static string ResolveDisplayLanguage(CultureInfo uiCulture)
    {
        if (uiCulture.Name.Length > 0)
        {
            return uiCulture.Name;
        }

        string language = uiCulture.TwoLetterISOLanguageName;
        return language.Length > 0 && !string.Equals(language, "iv", StringComparison.OrdinalIgnoreCase)
            ? language
            : FallbackLanguage;
    }

    /// <summary>映射 <c>ipwho.is</c> 的 <c>lang</c>。</summary>
    /// <param name="language">两字母语言代码，小写。</param>
    /// <returns>该接口支持的语言标识；不支持时为 <c>en</c>。</returns>
    private static string ResolveIpWhoisLanguage(string language) => language switch
    {
        // 简体中文是该接口唯一的中文标识，繁体区域同样使用它。
        "zh" => "zh-CN",

        // 葡萄牙语只有巴西变体。
        "pt" => "pt-BR",
        _ => IpWhoisLanguages.Contains(language) ? language : FallbackLanguage,
    };
}
