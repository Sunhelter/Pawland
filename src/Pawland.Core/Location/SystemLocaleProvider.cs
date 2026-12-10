using System.Globalization;

namespace Pawland.Core.Location;

/// <summary>
/// 系统区域与语言信号契约
/// </summary>
public interface ISystemLocaleProvider
{
    string RegionFormat { get; }
    bool IsMainlandChinaRegion { get; }
    string DisplayLanguage { get; }
    string IpWhoisLanguage { get; }
    string OpenMeteoLanguage { get; }
    string QWeatherLanguage { get; }
}

/// <summary>
/// 系统区域与语言信号读取
/// </summary>
public sealed class SystemLocaleProvider : ISystemLocaleProvider
{
    public const string MainlandRegionFormat = "CN";
    public const string FallbackLanguage = "en";

    private static readonly HashSet<string> IpWhoisLanguages =
        new(StringComparer.OrdinalIgnoreCase) { "en", "ja", "de", "fr", "es", "ru" };

    private static readonly HashSet<string> OpenMeteoLanguages =
        new(StringComparer.OrdinalIgnoreCase) { "en", "de", "fr", "es", "it", "pt", "ru", "tr", "hi", "ja", "zh" };

    private static readonly HashSet<string> QWeatherLanguages =
        new(StringComparer.OrdinalIgnoreCase) { "zh", "en", "ja", "de", "fr", "es", "ru", "pt", "hi", "th", "ar" };

    public SystemLocaleProvider(CultureInfo? culture = null, CultureInfo? uiCulture = null)
    {
        CultureInfo resolvedUiCulture = uiCulture ?? CultureInfo.CurrentUICulture;

        RegionFormat = ResolveRegionFormat(culture);
        DisplayLanguage = ResolveDisplayLanguage(resolvedUiCulture);

        string language = resolvedUiCulture.TwoLetterISOLanguageName.ToLowerInvariant();
        IpWhoisLanguage = ResolveIpWhoisLanguage(language);
        OpenMeteoLanguage = OpenMeteoLanguages.Contains(language) ? language : FallbackLanguage;
        QWeatherLanguage = QWeatherLanguages.Contains(language) ? language : FallbackLanguage;
    }

    public string RegionFormat { get; }
    public bool IsMainlandChinaRegion => string.Equals(RegionFormat, MainlandRegionFormat, StringComparison.OrdinalIgnoreCase);
    public string DisplayLanguage { get; }
    public string IpWhoisLanguage { get; }
    public string OpenMeteoLanguage { get; }
    public string QWeatherLanguage { get; }

    private static string ResolveRegionFormat(CultureInfo? culture)
    {
        try
        {
            RegionInfo region = culture is null ? RegionInfo.CurrentRegion : new RegionInfo(culture.Name);
            return region.TwoLetterISORegionName;
        }
        catch (ArgumentException)
        {
            // 固定区域性与中性区域名无对应的国家/地区代码。
            return string.Empty;
        }
    }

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

    private static string ResolveIpWhoisLanguage(string language) => language switch
    {
        // ipwho.is 的中文仅提供 zh-CN，葡萄牙语仅提供 pt-BR。
        "zh" => "zh-CN",
        "pt" => "pt-BR",
        _ => IpWhoisLanguages.Contains(language) ? language : FallbackLanguage,
    };
}
