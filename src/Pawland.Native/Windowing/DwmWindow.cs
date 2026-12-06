using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// 系统背景材质（<c>DWMWA_SYSTEMBACKDROP_TYPE</c>），取值对应 <c>DWM_SYSTEMBACKDROP_TYPE</c>。
/// 需要 Windows 11 22H2 及以上；旧系统会拒绝该属性。
/// </summary>
public enum SystemBackdropType
{
    /// <summary><c>DWMSBT_NONE</c>：不绘制任何系统材质，窗口使用自身背景色。</summary>
    None = 1,

    /// <summary><c>DWMSBT_MAINWINDOW</c>：Mica 云母，贴合桌面壁纸，供设置窗口等标准窗口使用。</summary>
    MainWindow = 2,

    /// <summary><c>DWMSBT_TRANSIENTWINDOW</c>：Acrylic 亚克力，适合浮层，供灵动岛胶囊与展开 Flyout 使用。</summary>
    TransientWindow = 3,

    /// <summary><c>DWMSBT_TABBEDWINDOW</c>：带标签页窗口的变体 Mica，当前未使用。</summary>
    TabbedWindow = 4,
}

/// <summary>
/// 窗口圆角偏好（<c>DWMWA_WINDOW_CORNER_PREFERENCE</c>），取值对应 <c>DWM_WINDOW_CORNER_PREFERENCE</c>。
/// </summary>
public enum WindowCornerPreference
{
    /// <summary><c>DWMWCP_DEFAULT</c>：交给系统决定。</summary>
    Default = 0,

    /// <summary><c>DWMWCP_DONOTROUND</c>：直角。</summary>
    DoNotRound = 1,

    /// <summary><c>DWMWCP_ROUND</c>：标准圆角，与系统通知面板一致。</summary>
    Round = 2,

    /// <summary><c>DWMWCP_ROUNDSMALL</c>：小圆角，用于紧凑浮层。</summary>
    RoundSmall = 3,
}

/// <summary>
/// DWM 原生材质与窗口外观（ADR-0006）。所有方法在旧版 Windows 上只会返回 <see langword="false"/>，
/// 不抛异常：调用方据此决定是否回退到实色背景。
/// </summary>
public static unsafe class DwmWindow
{
    /// <summary>设置系统背景材质：Mica 用于设置窗口，Acrylic 用于灵动岛与 Flyout。</summary>
    /// <param name="handle">目标窗口句柄。</param>
    /// <param name="backdrop">要应用的系统背景材质。</param>
    /// <returns>属性设置生效时返回 <see langword="true"/>；系统不支持时返回 <see langword="false"/>。</returns>
    public static bool TrySetBackdrop(IntPtr handle, SystemBackdropType backdrop)
        => TrySetIntAttribute(handle, WindowingInterop.DWMWA_SYSTEMBACKDROP_TYPE, (int)backdrop);

    /// <summary>设置窗口圆角偏好。</summary>
    /// <param name="handle">目标窗口句柄。</param>
    /// <param name="preference">窗口圆角策略。</param>
    /// <returns>属性设置生效时返回 <see langword="true"/>；系统不支持时返回 <see langword="false"/>。</returns>
    public static bool TrySetCornerPreference(IntPtr handle, WindowCornerPreference preference)
        => TrySetIntAttribute(handle, WindowingInterop.DWMWA_WINDOW_CORNER_PREFERENCE, (int)preference);

    /// <summary>
    /// 开关沉浸式深色模式（<c>DWMWA_USE_IMMERSIVE_DARK_MODE</c>）。
    /// 关闭时显式写入 0，让标题栏回到浅色，而不是依赖系统默认值。
    /// </summary>
    /// <param name="handle">目标窗口句柄。</param>
    /// <param name="enabled">为 <see langword="true"/> 时使用深色窗口边框。</param>
    /// <returns>属性设置生效时返回 <see langword="true"/>；系统不支持时返回 <see langword="false"/>。</returns>
    public static bool TrySetImmersiveDarkMode(IntPtr handle, bool enabled)
        => TrySetIntAttribute(handle, WindowingInterop.DWMWA_USE_IMMERSIVE_DARK_MODE, enabled ? 1 : 0);

    /// <summary>写入一个 DWORD 型 DWM 属性。</summary>
    /// <param name="handle">目标窗口句柄。</param>
    /// <param name="attribute">DWM 属性 ID。</param>
    /// <param name="value">属性值。</param>
    /// <returns><c>HRESULT</c> 为 <c>S_OK</c> 时返回 <see langword="true"/>。</returns>
    private static bool TrySetIntAttribute(IntPtr handle, int attribute, int value)
    {
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        // 旧版 Windows 对未知属性返回 E_INVALIDARG，此处统一按「未生效」处理。
        return WindowingInterop.DwmSetWindowAttribute(handle, attribute, &value, sizeof(int)) == 0;
    }
}
