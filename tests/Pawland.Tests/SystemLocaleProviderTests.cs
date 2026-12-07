using System.Globalization;
using Pawland.Core.Location;

namespace Pawland.Tests;

/// <summary>
/// 系统区域与语言映射测试（ADR-0007）：区域格式决定是否为中国大陆，显示语言按各接口
/// 支持的语言集安全映射，不支持的语言统一回退 <c>en</c>。
/// </summary>
public sealed class SystemLocaleProviderTests
{
    [Fact]
    public void SimplifiedChinese_MapsToMainlandRegionAndChineseParameters()
    {
        var provider = Create("zh-CN", "zh-CN");

        Assert.Equal("CN", provider.RegionFormat);
        Assert.True(provider.IsMainlandChinaRegion);
        Assert.Equal("zh-CN", provider.DisplayLanguage);
        Assert.Equal("zh-CN", provider.IpWhoisLanguage);
        Assert.Equal("zh", provider.OpenMeteoLanguage);
        Assert.Equal("zh", provider.QWeatherLanguage);
    }

    [Fact]
    public void TraditionalChinese_IsNotMainlandRegionButKeepsChineseParameters()
    {
        var provider = Create("zh-TW", "zh-TW");

        Assert.Equal("TW", provider.RegionFormat);
        Assert.False(provider.IsMainlandChinaRegion);
        Assert.Equal("zh-CN", provider.IpWhoisLanguage);
        Assert.Equal("zh", provider.OpenMeteoLanguage);
        Assert.Equal("zh", provider.QWeatherLanguage);
    }

    [Theory]
    [InlineData("en-US", "US", "en", "en", "en")]
    [InlineData("ja-JP", "JP", "ja", "ja", "ja")]
    [InlineData("de-DE", "DE", "de", "de", "de")]
    [InlineData("fr-FR", "FR", "fr", "fr", "fr")]
    [InlineData("es-ES", "ES", "es", "es", "es")]
    [InlineData("ru-RU", "RU", "ru", "ru", "ru")]
    public void SupportedLanguages_ArePassedThrough(
        string cultureName,
        string regionFormat,
        string ipWhois,
        string openMeteo,
        string qWeather)
    {
        var provider = Create(cultureName, cultureName);

        Assert.Equal(regionFormat, provider.RegionFormat);
        Assert.False(provider.IsMainlandChinaRegion);
        Assert.Equal(ipWhois, provider.IpWhoisLanguage);
        Assert.Equal(openMeteo, provider.OpenMeteoLanguage);
        Assert.Equal(qWeather, provider.QWeatherLanguage);
    }

    [Fact]
    public void Portuguese_UsesBrazilVariantForIpWhois()
    {
        var provider = Create("pt-BR", "pt-BR");

        Assert.Equal("BR", provider.RegionFormat);
        Assert.Equal("pt-BR", provider.IpWhoisLanguage);
        Assert.Equal("pt", provider.OpenMeteoLanguage);
        Assert.Equal("pt", provider.QWeatherLanguage);
    }

    [Fact]
    public void UnsupportedLanguage_FallsBackToEnglish()
    {
        var provider = Create("ko-KR", "ko-KR");

        Assert.Equal("KR", provider.RegionFormat);
        Assert.Equal("en", provider.IpWhoisLanguage);
        Assert.Equal("en", provider.OpenMeteoLanguage);
        Assert.Equal("en", provider.QWeatherLanguage);
    }

    [Fact]
    public void InvariantCulture_HasNoRegionFormat()
    {
        var provider = new SystemLocaleProvider(CultureInfo.InvariantCulture, CultureInfo.InvariantCulture);

        Assert.Equal(string.Empty, provider.RegionFormat);
        Assert.False(provider.IsMainlandChinaRegion);
        Assert.Equal("en", provider.DisplayLanguage);
        Assert.Equal("en", provider.IpWhoisLanguage);
    }

    [Fact]
    public void DefaultConstructor_ReadsCurrentSettingsWithoutThrowing()
    {
        var provider = new SystemLocaleProvider();

        Assert.True(provider.RegionFormat.Length is 0 or 2);
        Assert.NotEmpty(provider.IpWhoisLanguage);
        Assert.NotEmpty(provider.OpenMeteoLanguage);
        Assert.NotEmpty(provider.QWeatherLanguage);
    }

    /// <summary>用固定区域性构造读取器，避免测试依赖本机设置。</summary>
    /// <param name="cultureName">区域格式所用的区域性。</param>
    /// <param name="uiCultureName">显示语言。</param>
    /// <returns>读取器。</returns>
    private static SystemLocaleProvider Create(string cultureName, string uiCultureName)
        => new(new CultureInfo(cultureName), new CultureInfo(uiCultureName));
}
