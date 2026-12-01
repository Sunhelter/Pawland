using Pawland.Core.Forms;

namespace Pawland.Core.Views;

/// <summary>
/// 小猫视图契约（ADR-0003）：视图只报告画布尺寸与轮廓，不向 <c>App</c> 暴露任何绘制类型。
/// </summary>
/// <remarks>
/// 轮廓用于 <c>WM_NCHITTEST</c> 穿透判定（ADR-0002）：坐标相对画布左上角、单位 DIP，
/// 由 <see cref="OutlineComposer"/> 换算成屏幕物理像素后再交给命中测试。
/// 视图实现放在 <c>Pawland.Pet</c>，状态机、吸附与穿透判定只依赖本契约。
/// </remarks>
public interface IPetView
{
    /// <summary>画布尺寸（DIP），宿主窗口按它决定物理像素尺寸。</summary>
    PixelSize CanvasSize { get; }

    /// <summary>
    /// 当前姿态下的轮廓包围盒集合，相对画布左上角，单位 DIP。
    /// 允许返回空集合（例如姿态为完全透明时），宿主据此把整窗判为穿透。
    /// </summary>
    /// <returns>轮廓包围盒集合。</returns>
    IReadOnlyList<PixelRect> GetOutlineBounds();
}
