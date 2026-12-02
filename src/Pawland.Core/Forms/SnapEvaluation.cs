namespace Pawland.Core.Forms;

/// <summary>
/// 吸附评估结果：是否命中、命中哪条边缘、吸附（或对齐）后的窗口左上角。
/// </summary>
/// <param name="Edge">命中的边缘；<see cref="SnapEdges.None"/> 表示未命中。</param>
/// <param name="Position">命中后窗口左上角应落到的位置（物理像素）；未命中时该值无意义。</param>
public readonly record struct SnapEvaluation(SnapEdges Edge, PixelPoint Position)
{
    /// <summary>未命中任何边缘的结果。</summary>
    public static SnapEvaluation Miss => new(SnapEdges.None, default);

    /// <summary>是否命中某条可吸附边缘，命中即应显示磁吸预览。</summary>
    public bool IsHit => Edge != SnapEdges.None;

    /// <summary>释放后是否切换为岛态。上下两边成岛（ADR-0002 变更记录），左右只贴边对齐。</summary>
    public bool FormsIsland => Edge is SnapEdges.Top or SnapEdges.Bottom;

    /// <summary>是否只是贴边对齐（左右边框）：命中但不换形态。</summary>
    public bool IsEdgeAlignment => IsHit && !FormsIsland;
}
