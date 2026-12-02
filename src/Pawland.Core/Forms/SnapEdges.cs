namespace Pawland.Core.Forms;

/// <summary>
/// 参与吸附判定的工作区边缘集合。
/// </summary>
/// <remarks>
/// 位标志便于调用方按场景收窄可吸附范围（例如拖拽中只想预览顶边）。
/// <see cref="Top"/> 与 <see cref="Bottom"/> 命中后切换为岛态，左右边框只做贴边对齐，见 ADR-0002 变更记录。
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

    /// <summary>下边，命中后吸附成岛（ADR-0002 变更记录）。</summary>
    Bottom = 1 << 3,

    /// <summary>左右两侧。</summary>
    Sides = Left | Right,

    /// <summary>
    /// 默认参与判定的边缘：顶边与左右边框。底边成岛需调用方显式加入
    /// <see cref="Bottom"/>——现有 App 的展开逻辑仍按顶边胶囊处理（<see cref="SnapEvaluation.FormsIsland"/>），
    /// 在 App 适配前不能让默认拖拽突然变成底边岛。
    /// </summary>
    All = Top | Sides,
}
