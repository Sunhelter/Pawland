using System.Windows.Controls;
using Pawland.Core.Forms;
using Pawland.Core.Views;

namespace Pawland.Pet;

/// <summary>
/// 占位小猫视图：平涂矢量画的临时本体，用来跑通拖拽与顶边吸附的手感（ROADMAP Phase 1）。
/// </summary>
/// <remarks>
/// 只实现 <see cref="IPetViewHost"/> 契约，宿主窗口不接触任何 <c>Path</c> / <c>Ellipse</c>（ADR-0003）。
/// 轮廓包围盒按下面画布的绘制范围手写，与图形坐标一一对应：换造型时要同步改这里，
/// 否则 <c>WM_NCHITTEST</c> 的穿透边界会和画面错位。
/// </remarks>
public partial class PlaceholderCatView : UserControl, IPetViewHost
{
    /// <summary>画布宽度（DIP），与 XAML 中 <c>Canvas</c> 的 <c>Width</c> 一致。</summary>
    public const double CanvasWidth = 120.0;

    /// <summary>画布高度（DIP），与 XAML 中 <c>Canvas</c> 的 <c>Height</c> 一致。</summary>
    public const double CanvasHeight = 120.0;

    /// <summary>头与耳朵的轮廓范围（DIP），相对画布左上角。</summary>
    public static readonly PixelRect HeadBounds = new(28.0, 6.0, 64.0, 62.0);

    /// <summary>身体的轮廓范围（DIP）。</summary>
    public static readonly PixelRect BodyBounds = new(28.0, 56.0, 64.0, 52.0);

    /// <summary>尾巴的轮廓范围（DIP），按描边外沿留出余量。</summary>
    public static readonly PixelRect TailBounds = new(84.0, 56.0, 32.0, 44.0);

    /// <summary>创建占位视图。</summary>
    public PlaceholderCatView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    public PixelSize CanvasSize => new(CanvasWidth, CanvasHeight);

    /// <inheritdoc />
    public System.Windows.FrameworkElement Visual => this;

    /// <inheritdoc />
    public IReadOnlyList<PixelRect> GetOutlineBounds() => [HeadBounds, BodyBounds, TailBounds];
}
