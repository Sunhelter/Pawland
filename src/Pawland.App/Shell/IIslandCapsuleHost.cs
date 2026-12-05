using Pawland.Core.Capsules;
using Pawland.Core.Forms;

namespace Pawland.App.Shell;

/// <summary>
/// 收起态灵动岛的宿主契约。悬浮胶囊态用原生 Acrylic 非分层窗口，物理刘海附着态用分层透明
/// 窗口自绘矢量背景（ADR-0006）；协调器只依赖这个接口，不关心当前是哪一种。
/// </summary>
internal interface IIslandCapsuleHost
{
    /// <summary>鼠标左键按下并开始追踪拖拽时触发。</summary>
    event EventHandler<ShellPointerEventArgs>? PointerPressed;

    /// <summary>拖拽期间鼠标移动时触发。</summary>
    event EventHandler<ShellPointerEventArgs>? PointerMoved;

    /// <summary>指针释放（含捕获意外丢失）。</summary>
    event EventHandler<ShellPointerEventArgs>? PointerReleased;

    /// <summary>指针移入，用于展开卡片。</summary>
    event EventHandler? PointerEntered;

    /// <summary>指针移出，用于延时收起卡片。</summary>
    event EventHandler? PointerLeft;

    /// <summary>窗口原生句柄，未初始化时为 <see cref="IntPtr.Zero"/>。</summary>
    IntPtr Handle { get; }

    /// <summary>当前显示器 DPI 缩放，1.0 表示 100%。</summary>
    double Scale { get; }

    /// <summary>槽位宽度（DIP）。</summary>
    double Width { get; }

    /// <summary>槽位高度（DIP）。</summary>
    double Height { get; }

    /// <summary>窗口的物理像素尺寸。</summary>
    PixelSize PhysicalSize { get; }

    /// <summary>提前建好原生句柄，供按 DPI 换算落点。</summary>
    void EnsureHandleCreated();

    /// <summary>应用外观、槽位开关与预设宽度档位；仅在槽位变化或切换外观时调用。</summary>
    /// <param name="appearance">收起态外观形态。</param>
    /// <param name="weatherEnabled">是否显示天气槽位。</param>
    /// <param name="quotaEnabled">是否显示模型用量槽位。</param>
    void ApplyLayout(IslandAppearance appearance, bool weatherEnabled, bool quotaEnabled);

    /// <summary>按停靠边刷新轮廓方向（仅附着态有实际效果）。</summary>
    /// <param name="edge">停靠边。</param>
    void ApplyDockEdge(IslandDockEdge edge);

    /// <summary>更新收起态槽位展示的天气与模型用量内容。</summary>
    /// <param name="weather">天气快照，可以为 <see langword="null"/>。</param>
    /// <param name="aiQuota">当前轮播到的额度快照，可以为 <see langword="null"/>。</param>
    void UpdateContent(WeatherSnapshot? weather, AiQuotaSnapshot? aiQuota);

    /// <summary>把窗口移到屏幕物理像素位置并显示。</summary>
    /// <param name="position">窗口左上角（物理像素）。</param>
    void ShowAt(PixelPoint position);

    /// <summary>按物理像素移动窗口，不改尺寸。</summary>
    /// <param name="position">窗口左上角（物理像素）。</param>
    void MoveTo(PixelPoint position);

    /// <summary>隐藏收起态宿主窗口。</summary>
    void Hide();

    /// <summary>切换磁吸预览态视觉效果。</summary>
    /// <param name="isGhost">为 <see langword="true"/> 时进入预览态。</param>
    void SetGhost(bool isGhost);

    /// <summary>静默结束拖拽状态：脱岛时把捕获交给小猫窗口。</summary>
    void EndDragStateSilently();

    /// <summary>取消拖拽并释放捕获，用于 <c>Esc</c> 回退。</summary>
    void CancelPointerDrag();
}
