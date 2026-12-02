namespace Pawland.Core.Forms;

/// <summary>展开态 Flyout 相对收起态胶囊的弹出方向（ADR-0006）。</summary>
public enum FlyoutDirection
{
    /// <summary>在胶囊下方弹出。</summary>
    Down = 0,

    /// <summary>在胶囊上方弹出。</summary>
    Up = 1,

    /// <summary>在胶囊右侧弹出。</summary>
    Right = 2,

    /// <summary>在胶囊左侧弹出。</summary>
    Left = 3,
}

/// <summary>展开态 Flyout 的方向与落点（物理像素，左上角）。</summary>
/// <param name="Direction">弹出方向。</param>
/// <param name="Position">Flyout 窗口左上角，已钳制在工作区内。</param>
public readonly record struct FlyoutPlacement(FlyoutDirection Direction, PixelPoint Position);
