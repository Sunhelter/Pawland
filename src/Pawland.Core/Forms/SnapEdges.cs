namespace Pawland.Core.Forms;

/// <summary>
/// 参与吸附判定的工作区边缘集合。
/// </summary>
/// <remarks>
/// 位标志便于调用方按场景收窄可吸附范围（如拖拽中仅预览顶边）。
/// 命中 <see cref="Top"/> 与 <see cref="Bottom"/> 后切换为岛态，左右边框仅做贴边对齐，见 ADR-0002。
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

    /// <summary>下边，命中后吸附成岛（ADR-0002）。</summary>
    Bottom = 1 << 3,

    /// <summary>左右两侧。</summary>
    Sides = Left | Right,

    /// <summary>
    /// 默认参与判定的边缘：顶边与左右边框。底边成岛需由调用方显式加入
    /// <see cref="Bottom"/>，以便在宿主界面完成适配前保持默认拖拽行为不变。
    /// </summary>
    All = Top | Sides,
}
