using Pawland.Core.Forms;

namespace Pawland.Core.Views;

/// <summary>
/// 小猫视图契约
/// </summary>
public interface IPetView
{
    PixelSize CanvasSize { get; }

    /// <summary>
    /// 取当前姿态轮廓包围盒
    /// </summary>
    IReadOnlyList<PixelRect> GetOutlineBounds();
}
