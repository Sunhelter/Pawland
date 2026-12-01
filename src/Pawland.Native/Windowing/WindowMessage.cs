namespace Pawland.Native.Windowing;

/// <summary>
/// <c>App</c> 层 <c>HwndSource</c> 钩子需要匹配的窗口消息号。
/// 原生常量集中在 <c>WindowingInterop</c>，但它对本程序集外不可见，这里按需公开少量只读值，
/// 避免调用方各自抄字面量。
/// </summary>
public static class WindowMessage
{
    /// <summary><c>WM_NCHITTEST</c>：命中测试，<c>lParam</c> 为屏幕坐标。</summary>
    public const int HitTest = 0x0084;

    /// <summary><c>WM_HOTKEY</c>：已注册的系统热键被按下。</summary>
    public const int Hotkey = 0x0312;

    /// <summary><c>WM_SETTINGCHANGE</c>：系统设置变化，深浅色模式切换时会广播。</summary>
    public const int SettingChange = 0x001A;
}
