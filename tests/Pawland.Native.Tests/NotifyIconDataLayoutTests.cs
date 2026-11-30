using System.Runtime.InteropServices;
using Pawland.Native.Interop;

namespace Pawland.Native.Tests;

/// <summary>
/// NOTIFYICONDATAW 的结构体尺寸与字段偏移是 P/Invoke 的关键假设：写错不会被编译器发现，
/// 只会在运行时让外壳读到错误偏移（图标、提示或回调静默失效）。
/// </summary>
public sealed class NotifyIconDataLayoutTests
{
    private const int ExpectedSizeOnX64 = 976;

    [Fact]
    public unsafe void StructSize_MatchesShellApiHeader()
    {
        Assert.Equal(ExpectedSizeOnX64, sizeof(NOTIFYICONDATAW));
    }

    [Fact]
    public void ToolTipBuffer_StartsRightAfterIconHandle()
    {
        // hIcon 之后紧跟 szTip(128 WCHAR)，偏移一旦漂移，提示文本会写进错误字段。
        Assert.Equal(40, Marshal.OffsetOf<NOTIFYICONDATAW>(nameof(NOTIFYICONDATAW.szTip)).ToInt32());
    }
}
