using System.Windows.Controls;
using Pawland.Core.Forms;

namespace Pawland.Pet;

/// <summary>
/// 占位小猫视图：平涂矢量实现的临时本体，用于承载拖拽与顶边吸附交互。
/// </summary>
/// <remarks>
/// 仅实现 <see cref="IPetViewHost"/> 契约，宿主窗口不接触任何 <c>Path</c> / <c>Ellipse</c>（ADR-0003）。
/// 轮廓包围盒按画布绘制范围手动维护，与图形坐标一一对应；调整造型时须同步更新，
/// 否则 <c>WM_NCHITTEST</c> 的穿透边界将与画面错位。
/// </remarks>
internal sealed partial class PlaceholderCatView : UserControl, IPetViewHost
{
    /// <summary>画布宽度（DIP），与 XAML 中 <c>Canvas</c> 的 <c>Width</c> 一致。</summary>
    internal const double CanvasWidth = 120.0;

    /// <summary>画布高度（DIP），与 XAML 中 <c>Canvas</c> 的 <c>Height</c> 一致。</summary>
    internal const double CanvasHeight = 120.0;

    /// <summary>头与耳朵的轮廓范围（DIP），相对画布左上角。</summary>
    internal static readonly PixelRect HeadBounds = new(28.0, 6.0, 64.0, 62.0);

    /// <summary>身体的轮廓范围（DIP）。</summary>
    internal static readonly PixelRect BodyBounds = new(28.0, 56.0, 64.0, 52.0);

    /// <summary>尾巴的轮廓范围（DIP），按描边外沿留出余量。</summary>
    internal static readonly PixelRect TailBounds = new(84.0, 56.0, 32.0, 44.0);

    private static readonly PixelRect[] CachedOutlineBounds = [HeadBounds, BodyBounds, TailBounds];

    /// <summary>初始化占位小猫视图。</summary>
    internal PlaceholderCatView()
    {
        InitializeComponent();
    }

    /// <inheritdoc />
    public PixelSize CanvasSize => new(CanvasWidth, CanvasHeight);

    /// <inheritdoc />
    public System.Windows.FrameworkElement Visual => this;

    /// <inheritdoc />
    public IReadOnlyList<PixelRect> GetOutlineBounds() => CachedOutlineBounds;
}
