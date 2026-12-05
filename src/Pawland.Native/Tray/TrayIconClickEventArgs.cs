namespace Pawland.Native.Tray;

/// <summary>
/// 托盘图标点击事件参数。<see cref="ScreenX"/> / <see cref="ScreenY"/> 为回调携带的屏幕像素锚点，
/// 即任务栏上图标的位置，可直接用于定位弹出的菜单。
/// </summary>
/// <param name="kind">点击类型。</param>
/// <param name="screenX">屏幕坐标 X（像素）。</param>
/// <param name="screenY">屏幕坐标 Y（像素）。</param>
public sealed class TrayIconClickEventArgs(TrayIconClickKind kind, int screenX, int screenY) : EventArgs
{
    /// <summary>触发事件的点击类型。</summary>
    public TrayIconClickKind Kind { get; } = kind;

    /// <summary>屏幕坐标 X（像素）。</summary>
    public int ScreenX { get; } = screenX;

    /// <summary>屏幕坐标 Y（像素）。</summary>
    public int ScreenY { get; } = screenY;
}
