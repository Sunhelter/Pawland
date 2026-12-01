namespace Pawland.Core.Forms;

/// <summary>
/// 一次拖拽会话的起点记录，用于取消时回退到拖拽前的形态与位置（ADR-0002）。
/// </summary>
/// <param name="OriginForm">按下时的形态，只可能是 <see cref="PetForm.Free"/> 或 <see cref="PetForm.Islanded"/>。</param>
/// <param name="OriginPosition">按下时的窗口左上角（物理像素）。</param>
/// <param name="OriginPointer">按下时的指针位置（物理像素），岛态据此判断是否向下拖离阈值。</param>
public readonly record struct DragSession(PetForm OriginForm, PixelPoint OriginPosition, PixelPoint OriginPointer);
