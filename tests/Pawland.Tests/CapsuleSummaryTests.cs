using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>收起态摘要文案的测试（ADR-0007）：数值取整、缺数据展示固定占位符。</summary>
public sealed class CapsuleSummaryTests
{
    [Theory]
    [InlineData(24.0, "24°")]
    [InlineData(24.4, "24°")]
    [InlineData(24.5, "25°")]
    [InlineData(-3.6, "-4°")]
    public void FormatTemperature_RoundsToWholeDegrees(double celsius, string expected)
        => Assert.Equal(expected, CapsuleSummary.FormatTemperature(celsius));

    [Fact]
    public void FormatTemperature_FallsBackToPlaceholderWithoutData()
    {
        Assert.Equal("--°", CapsuleSummary.FormatTemperature(null));
        Assert.Equal("--°", CapsuleSummary.FormatTemperature(double.NaN));
        Assert.Equal("--°", CapsuleSummary.FormatTemperature(double.PositiveInfinity));
    }

    [Theory]
    [InlineData(35.0, "35%")]
    [InlineData(35.4, "35%")]
    [InlineData(99.6, "100%")]
    [InlineData(-5.0, "0%")]
    [InlineData(180.0, "100%")]
    public void FormatPercent_RoundsAndClamps(double percent, string expected)
        => Assert.Equal(expected, CapsuleSummary.FormatPercent(percent));

    [Fact]
    public void FormatPercent_FallsBackToPlaceholderWithoutData()
    {
        Assert.Equal("--%", CapsuleSummary.FormatPercent(null));
        Assert.Equal("--%", CapsuleSummary.FormatPercent(double.NaN));
    }

    [Fact]
    public void FormatWeatherTemperature_UsesSnapshotTemperature()
    {
        var snapshot = new WeatherSnapshot { TemperatureCelsius = 18.6 };

        Assert.Equal("19°", CapsuleSummary.FormatWeatherTemperature(snapshot));
        Assert.Equal("--°", CapsuleSummary.FormatWeatherTemperature(null));
    }

    [Fact]
    public void FormatQuotaPercent_UsesAggregateTightestWindow()
    {
        AiQuotaAggregate aggregate = AiQuotaAggregate.Create(
        [
            new AiQuotaSnapshot
            {
                Provider = AiQuotaProviderKind.GeminiWeb,
                Windows = [new QuotaWindow { Label = "每周", RemainingPercent = 35.2 }],
            },
            new AiQuotaSnapshot
            {
                Provider = AiQuotaProviderKind.WorkBuddy,
                Windows = [new QuotaWindow { Label = "积分", RemainingAmount = 120, Unit = "积分" }],
            },
        ]);

        Assert.Equal("35%", CapsuleSummary.FormatQuotaPercent(aggregate));
        Assert.Equal("--%", CapsuleSummary.FormatQuotaPercent(AiQuotaAggregate.Empty));
        Assert.Equal("--%", CapsuleSummary.FormatQuotaPercent(null));
    }

    [Theory]
    [InlineData(WeatherCondition.Clear, "☀")]
    [InlineData(WeatherCondition.PartlyCloudy, "⛅")]
    [InlineData(WeatherCondition.Cloudy, "☁")]
    [InlineData(WeatherCondition.Snow, "❄")]
    public void WeatherGlyph_MapsConditionToSingleGlyph(WeatherCondition condition, string expected)
        => Assert.Equal(expected, CapsuleSummary.WeatherGlyph(condition));

    [Fact]
    public void WeatherGlyph_UsesUnknownGlyphForUnknownCondition()
        => Assert.Equal(CapsuleSummary.UnknownGlyph, CapsuleSummary.WeatherGlyph(WeatherCondition.Unknown));
}
