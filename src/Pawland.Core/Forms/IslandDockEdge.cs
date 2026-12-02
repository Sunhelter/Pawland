namespace Pawland.Core.Forms;

/// <summary>灵动岛停靠的工作区边缘（ADR-0002 / ADR-0006）。</summary>
public enum IslandDockEdge
{
    /// <summary>贴工作区上边。</summary>
    Top = 0,

    /// <summary>贴工作区下边。</summary>
    Bottom = 1,

    /// <summary>贴工作区左边。</summary>
    Left = 2,

    /// <summary>贴工作区右边。</summary>
    Right = 3,
}
