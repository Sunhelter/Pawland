using System.Windows.Controls;
using Pawland.Core.Forms;

namespace Pawland.Pet;

/// <summary>
/// 占位小猫视图
/// </summary>
internal sealed partial class PlaceholderCatView : UserControl, IPetViewHost
{
    internal const double CanvasWidth = 120.0;
    internal const double CanvasHeight = 120.0;

    // 轮廓包围盒（DIP）须与 XAML 画布图形同步，否则 WM_NCHITTEST 穿透边界会错位。
    internal static readonly PixelRect HeadBounds = new(28.0, 6.0, 64.0, 62.0);
    internal static readonly PixelRect BodyBounds = new(28.0, 56.0, 64.0, 52.0);
    internal static readonly PixelRect TailBounds = new(84.0, 56.0, 32.0, 44.0);

    private static readonly PixelRect[] CachedOutlineBounds = [HeadBounds, BodyBounds, TailBounds];

    internal PlaceholderCatView()
    {
        InitializeComponent();
    }

    public PixelSize CanvasSize => new(CanvasWidth, CanvasHeight);

    public System.Windows.FrameworkElement Visual => this;

    public IReadOnlyList<PixelRect> GetOutlineBounds() => CachedOutlineBounds;
}
