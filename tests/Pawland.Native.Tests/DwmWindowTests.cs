using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// DWM 材质与圆角封装：枚举取值必须与 dwmapi.h 对齐，否则旧窗口属性会被拒绝或误设；
/// 句柄无效时一律返回 <see langword="false"/> 而不抛异常（ADR-0006）。
/// </summary>
public sealed class DwmWindowTests
{
    [Theory]
    [InlineData(SystemBackdropType.None, 1)]
    [InlineData(SystemBackdropType.MainWindow, 2)]
    [InlineData(SystemBackdropType.TransientWindow, 3)]
    [InlineData(SystemBackdropType.TabbedWindow, 4)]
    public void SystemBackdropType_MatchesDwmSystemBackdropType(SystemBackdropType value, int expected)
    {
        Assert.Equal(expected, (int)value);
    }

    [Theory]
    [InlineData(WindowCornerPreference.Default, 0)]
    [InlineData(WindowCornerPreference.DoNotRound, 1)]
    [InlineData(WindowCornerPreference.Round, 2)]
    [InlineData(WindowCornerPreference.RoundSmall, 3)]
    public void WindowCornerPreference_MatchesDwmWindowCornerPreference(WindowCornerPreference value, int expected)
    {
        Assert.Equal(expected, (int)value);
    }

    [Theory]
    [InlineData(SystemBackdropType.None)]
    [InlineData(SystemBackdropType.MainWindow)]
    [InlineData(SystemBackdropType.TransientWindow)]
    public void TrySetBackdrop_WithZeroHandle_ReturnsFalse(SystemBackdropType backdrop)
    {
        Assert.False(DwmWindow.TrySetBackdrop(IntPtr.Zero, backdrop));
    }

    [Theory]
    [InlineData(WindowCornerPreference.Default)]
    [InlineData(WindowCornerPreference.Round)]
    [InlineData(WindowCornerPreference.RoundSmall)]
    public void TrySetCornerPreference_WithZeroHandle_ReturnsFalse(WindowCornerPreference preference)
    {
        Assert.False(DwmWindow.TrySetCornerPreference(IntPtr.Zero, preference));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TrySetImmersiveDarkMode_WithZeroHandle_ReturnsFalse(bool enabled)
    {
        Assert.False(DwmWindow.TrySetImmersiveDarkMode(IntPtr.Zero, enabled));
    }

    [Fact]
    public void TrySetBackdrop_OnLegacySystem_ReportsFailureWithoutThrowing()
    {
        // 有效但不属于本进程的窗口句柄无法伪造，这里用无效句柄覆盖“非零 HRESULT 只返回 false”的分支。
        Assert.False(DwmWindow.TrySetBackdrop(new IntPtr(0x1234), SystemBackdropType.TransientWindow));
    }
}
