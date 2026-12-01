namespace Pawland.Core.Forms;

/// <summary>
/// 岛体代理的形态。小猫与灵动岛是同一实体的两种表现，共用同一份位置与状态（ADR-0002）。
/// </summary>
public enum PetForm
{
    /// <summary>桌面自由态：小猫停在右下角或上次记忆位置，窗口不贴边。</summary>
    Free,

    /// <summary>拖拽中：跟随指针，暂停弹簧与吸附判定。</summary>
    Dragging,

    /// <summary>吸附过渡：由弹簧从释放点插值到吸附点。</summary>
    Snapping,

    /// <summary>岛态：贴边悬浮，布局切换为灵动岛。</summary>
    Islanded,
}
