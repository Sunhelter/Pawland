namespace Pawland.Core.Forms;

/// <summary>
/// 灵动岛两块窗口的摆放纯函数：收起态胶囊贴工作区顶边居中，展开态 Flyout 卡片在胶囊正下方（ADR-0006）。
/// </summary>
/// <remarks>
/// 收起与展开各用一块固定尺寸的窗口，展开只是显隐与淡入，不做尺寸过渡，
/// 因此这里只算位置、不算尺寸（AGENTS.md 禁止每帧改窗口尺寸）。
/// 全部输入输出都是物理像素，DIP 换算由平台层完成（ADR-0002）。
/// </remarks>
public static class IslandPlacement
{
    /// <summary>胶囊与 Flyout 之间的默认留白，8 逻辑像素（Fluent 2 的 8px 网格）。</summary>
    public const double DefaultFlyoutGapDip = 8.0;

    /// <summary>
    /// 收起态胶囊的落点：贴合工作区 <c>rcWork</c> 顶边并水平居中。
    /// </summary>
    /// <param name="capsuleSize">胶囊尺寸（物理像素）。</param>
    /// <param name="workArea">目标显示器的工作区 <c>rcWork</c>。</param>
    /// <returns>胶囊窗口左上角，已按工作区钳制。</returns>
    public static PixelPoint CapsuleTopCenter(PixelSize capsuleSize, PixelRect workArea)
        => WorkAreaGeometry.TopCenter(capsuleSize, workArea);

    /// <summary>
    /// 展开态 Flyout 的落点：与胶囊同轴居中，纵向紧贴胶囊下沿留出 <paramref name="gapPixels"/>。
    /// </summary>
    /// <param name="capsuleBounds">胶囊当前矩形（物理像素）。</param>
    /// <param name="flyoutSize">Flyout 尺寸（物理像素）。</param>
    /// <param name="workArea">胶囊所在显示器的工作区，用于钳制，避免卡片落到任务栏下方或屏幕外。</param>
    /// <param name="gapPixels">
    /// 胶囊与卡片的纵向间距（物理像素）。调用方按 DPI 把 8 逻辑像素换算后传入。
    /// </param>
    /// <returns>Flyout 窗口左上角，已按工作区钳制。</returns>
    public static PixelPoint FlyoutBelow(PixelRect capsuleBounds, PixelSize flyoutSize, PixelRect workArea, double gapPixels)
    {
        NumericGuard.NonNegative(gapPixels, nameof(gapPixels));

        if (capsuleBounds.IsEmpty)
        {
            return WorkAreaGeometry.TopCenter(flyoutSize, workArea);
        }

        var centered = new PixelPoint(
            capsuleBounds.CenterX - (flyoutSize.Width / 2.0),
            capsuleBounds.Bottom + gapPixels);

        return WorkAreaGeometry.ClampToWorkArea(centered, flyoutSize, workArea);
    }
}
