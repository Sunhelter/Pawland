using Pawland.Core.Forms;

namespace Pawland.App.Shell;

/// <summary>
/// 宿主窗口上报给协调器的指针事件参数，坐标统一为屏幕物理像素（ADR-0002）。
/// </summary>
internal sealed class ShellPointerEventArgs : EventArgs
{
    /// <param name="pointer">指针的屏幕物理像素坐标。</param>
    public ShellPointerEventArgs(PixelPoint pointer) => Pointer = pointer;

    /// <summary>指针的屏幕物理像素坐标。</summary>
    public PixelPoint Pointer { get; }
}
