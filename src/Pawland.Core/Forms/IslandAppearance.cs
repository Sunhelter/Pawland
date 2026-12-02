namespace Pawland.Core.Forms;

/// <summary>灵动岛收起态的两种外观形态（ADR-0006）。</summary>
public enum IslandAppearance
{
    /// <summary>悬浮胶囊态：原生 Acrylic，距工作区边缘有可配置留白。</summary>
    FloatingCapsule = 0,

    /// <summary>物理刘海附着态：平齐贴紧工作区边缘，反向圆角随停靠边翻转。</summary>
    NotchAttached = 1,
}
