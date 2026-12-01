namespace Pawland.Core.Forms;

/// <summary>
/// 参与吸附判定的工作区边缘集合。
/// </summary>
/// <remarks>
/// 位标志便于调用方按场景收窄可吸附范围（例如拖拽中只想预览顶边）。
/// 当前只有 <see cref="Top"/> 会切换形态，见 ADR-0002。
/// </remarks>
[Flags]
public enum SnapEdges
{
    /// <summary>不吸附任何边缘。</summary>
    None = 0,

    /// <summary>顶边，命中后吸附成岛。</summary>
    Top = 1 << 0,

    /// <summary>左边框，仅贴边对齐，不换形态。</summary>
    Left = 1 << 1,

    /// <summary>右边框，仅贴边对齐，不换形态。</summary>
    Right = 1 << 2,

    /// <summary>左右两侧。</summary>
    Sides = Left | Right,

    /// <summary>全部支持判定的边缘。</summary>
    All = Top | Sides,
}
