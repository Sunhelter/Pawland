namespace Pawland.Core.Forms;

/// <summary>灵动岛的定位方式（ADR-0002 / ADR-0006）。</summary>
public enum IslandPositionMode
{
    /// <summary>贴工作区指定边停靠。</summary>
    Docked = 0,

    /// <summary>在工作区内自由移动，使用记忆坐标。</summary>
    Free = 1,
}
