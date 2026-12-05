using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>
/// <c>App</c> 层 <c>HwndSource</c> 钩子需要匹配的窗口消息号。
/// 原生常量集中在 <c>WindowingInterop</c>，由于其对程序集外不可见，这里按需公开只读转发，
/// 避免调用方重复硬编码消息号。
/// </summary>
public static class WindowMessage
{
    /// <summary><c>WM_NCHITTEST</c>：命中测试，<c>lParam</c> 为屏幕坐标。</summary>
    public const int HitTest = WindowingInterop.WM_NCHITTEST;

    /// <summary><c>WM_HOTKEY</c>：已注册的系统热键被按下。</summary>
    public const int Hotkey = WindowingInterop.WM_HOTKEY;

    /// <summary><c>WM_SETTINGCHANGE</c>：系统设置变化，深浅色模式切换时会广播。</summary>
    public const int SettingChange = WindowingInterop.WM_SETTINGCHANGE;
}
