namespace Pawland.Native.Windowing;

/// <summary>
/// 扩展窗口样式（<c>GWL_EXSTYLE</c>）的位运算。抽成纯函数，便于在不创建窗口的前提下验证掩码行为。
/// </summary>
public static class ExtendedWindowStyle
{
    /// <summary><c>WS_EX_TOOLWINDOW</c>：工具窗口，不出现在任务栏与 Alt+Tab 列表中。</summary>
    public const int ToolWindow = 0x0000_0080;

    /// <summary><c>WS_EX_NOACTIVATE</c>：鼠标点击不激活窗口，也不抢走前台焦点。</summary>
    public const int NoActivate = 0x0800_0000;

    /// <summary><c>WS_EX_TOPMOST</c>：置顶。仅用于查询样式位，置顶实际通过 <c>SetWindowPos</c> 设置。</summary>
    public const int TopMost = 0x0000_0008;

    /// <summary>
    /// <c>WS_EX_APPWINDOW</c>：强制窗口出现在任务栏。它会压过 <c>WS_EX_TOOLWINDOW</c> 的效果，
    /// 因此置工具窗样式时必须一并清除。
    /// </summary>
    public const int AppWindow = 0x0004_0000;

    /// <summary>
    /// Pawland 所有桌面窗口（灵动岛、小猫本体）必须同时具备的扩展样式组合（ADR-0006）：
    /// 不抢焦点、不入任务栏。
    /// </summary>
    public const int NonActivatingToolWindowMask = NoActivate | ToolWindow;

    /// <summary>
    /// 追加不抢焦点工具窗样式，保留其它样式位。
    /// 同时清除 <see cref="AppWindow"/>：该位会强制窗口留在任务栏，必须一起去掉。
    /// </summary>
    /// <param name="exStyle">当前扩展样式。</param>
    /// <returns>追加后的扩展样式。</returns>
    public static int AddNonActivatingToolWindow(int exStyle)
        => (exStyle & ~AppWindow) | NonActivatingToolWindowMask;

    /// <summary>
    /// 移除不抢焦点工具窗样式，保留其它样式位。
    /// 已清除的 <see cref="AppWindow"/> 不会自动还原，需要留在任务栏时由调用方自行补回。
    /// </summary>
    /// <param name="exStyle">当前扩展样式。</param>
    /// <returns>移除后的扩展样式。</returns>
    public static int RemoveNonActivatingToolWindow(int exStyle) => exStyle & ~NonActivatingToolWindowMask;

    /// <summary>判断扩展样式是否已同时具备不抢焦点与工具窗两位。</summary>
    /// <param name="exStyle">当前扩展样式。</param>
    /// <returns>两位都已设置时返回 <see langword="true"/>。</returns>
    public static bool HasNonActivatingToolWindow(int exStyle)
        => (exStyle & NonActivatingToolWindowMask) == NonActivatingToolWindowMask;

    /// <summary>判断扩展样式是否带置顶位。</summary>
    /// <param name="exStyle">当前扩展样式。</param>
    /// <returns>置顶位已设置时返回 <see langword="true"/>。</returns>
    public static bool HasTopMost(int exStyle) => (exStyle & TopMost) == TopMost;
}
