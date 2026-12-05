using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// DIP ↔ 物理像素换算（ADR-0002）：DPI 缺失时回退至 96，物理像素结果必须落在整数上。
/// </summary>
public sealed class DpiConversionTests
{
    [Theory]
    [InlineData(0u, 96u)]
    [InlineData(96u, 96u)]
    [InlineData(120u, 120u)]
    [InlineData(144u, 144u)]
    [InlineData(192u, 192u)]
    public void Normalize_FallsBackToDefaultDpi(uint dpi, uint expected)
    {
        Assert.Equal(expected, DpiConversion.Normalize(dpi));
    }

    [Theory]
    [InlineData(96u, 1.0)]
    [InlineData(120u, 1.25)]
    [InlineData(144u, 1.5)]
    [InlineData(192u, 2.0)]
    [InlineData(0u, 1.0)]
    public void Scale_MapsDpiToRatio(uint dpi, double expected)
    {
        Assert.Equal(expected, DpiConversion.Scale(dpi), 3);
    }

    [Theory]
    [InlineData(24.0, 96u, 24.0)]
    [InlineData(24.0, 144u, 36.0)]
    [InlineData(10.0, 120u, 13.0)]
    [InlineData(0.0, 192u, 0.0)]
    [InlineData(-1920.0, 144u, -2880.0)]
    public void ToPixels_ConvertsAndRoundsToWholePixel(double dips, uint dpi, double expected)
    {
        Assert.Equal(expected, DpiConversion.ToPixels(dips, dpi));
    }

    [Theory]
    [InlineData(48.0, 144u, 32.0)]
    [InlineData(96.0, 96u, 96.0)]
    [InlineData(-2880.0, 192u, -1440.0)]
    public void ToDips_ConvertsBack(double pixels, uint dpi, double expected)
    {
        Assert.Equal(expected, DpiConversion.ToDips(pixels, dpi));
    }

    [Fact]
    public void ToPixels_RoundTripsThroughToDips()
    {
        const uint dpi = 144u;
        var original = new PixelPoint(320, 180);

        PixelPoint pixels = DpiConversion.ToPixels(original, dpi);
        PixelPoint restored = DpiConversion.ToDips(pixels, dpi);

        Assert.Equal(new PixelPoint(480, 270), pixels);
        Assert.Equal(original, restored);
    }

    [Fact]
    public void ToPixels_Rect_ScalesAllComponents()
    {
        var rect = new PixelRect(10, 20, 30, 40);

        PixelRect scaled = DpiConversion.ToPixels(rect, 144u);

        Assert.Equal(new PixelRect(15, 30, 45, 60), scaled);
    }

    [Fact]
    public void ToDips_Rect_ScalesAllComponents()
    {
        var rect = new PixelRect(15, 30, 45, 60);

        PixelRect scaled = DpiConversion.ToDips(rect, 144u);

        Assert.Equal(new PixelRect(10, 20, 30, 40), scaled);
    }

    [Fact]
    public void ToPixels_Point_WithZeroDpi_UsesDefaultScale()
    {
        Assert.Equal(new PixelPoint(42, -8), DpiConversion.ToPixels(new PixelPoint(42, -8), 0u));
    }

    [Fact]
    public void DefaultDpi_Is96()
    {
        Assert.Equal(96u, DpiConversion.DefaultDpi);
    }
}
