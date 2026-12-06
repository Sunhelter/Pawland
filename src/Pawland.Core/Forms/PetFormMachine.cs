namespace Pawland.Core.Forms;

/// <summary>
/// 形态状态机：驱动小猫本体态与灵动岛态之间的切换，记录拖拽起点以支持取消回退。
/// </summary>
/// <remarks>
/// <para>严格按 ADR-0002 的转换规则实现，纯逻辑、零 WPF/Win32 依赖：</para>
/// <list type="bullet">
/// <item><description><see cref="PetForm.Free"/> 按下 → <see cref="PetForm.Dragging"/>；释放命中顶边 → <see cref="PetForm.Snapping"/>，弹簧收敛后 → <see cref="PetForm.Islanded"/>；未命中 → <see cref="PetForm.Free"/>。</description></item>
/// <item><description><see cref="PetForm.Islanded"/> 向下拖离超过阈值 → <see cref="PetForm.Dragging"/>，释放后按同一规则判定。</description></item>
/// <item><description>拖拽会话中取消（<c>Esc</c>）→ 回退到拖拽前的形态与位置。</description></item>
/// </list>
/// <para>吸附判定不在这里：调用方先用 <see cref="SnapEvaluator"/> 算出 <see cref="SnapEvaluation"/>，
/// 再交给 <see cref="EndDrag"/>。状态机只负责形态与位置，便于单独测试。</para>
/// <para><see cref="Position"/> 是窗口左上角的物理像素坐标，与 <see cref="SnapEvaluation.Position"/> 同一坐标系。</para>
/// </remarks>
public sealed class PetFormMachine
{
    /// <summary>默认脱岛阈值，24 逻辑像素；真机应传入按 DPI 换算后的物理像素。</summary>
    public const double DefaultDetachThresholdDip = 24.0;

    private double _detachThresholdPixels;

    private DragSession? _drag;

    /// <summary>初始化形态状态机。</summary>
    /// <param name="initialPosition">初始窗口左上角（物理像素），首次启动取主屏右下角默认落点。</param>
    /// <param name="detachThresholdPixels">
    /// 岛态向下拖离超过该距离（物理像素）才脱岛。默认按 1 倍 DPI 的 24 逻辑像素。
    /// </param>
    public PetFormMachine(PixelPoint initialPosition, double detachThresholdPixels = DefaultDetachThresholdDip)
    {
        NumericGuard.NonNegative(detachThresholdPixels, nameof(detachThresholdPixels));

        Position = initialPosition;
        DetachThresholdPixels = detachThresholdPixels;
    }

    /// <summary>当前形态。</summary>
    public PetForm Form { get; private set; } = PetForm.Free;

    /// <summary>当前窗口左上角（物理像素）。</summary>
    public PixelPoint Position { get; private set; }

    /// <summary>
    /// 进行中的拖拽会话；为 <see langword="null"/> 表示当前无待回退的起点。
    /// <see cref="PetForm.Snapping"/> 期间会话仍然保留，使吸附过渡中途按 <c>Esc</c> 也能回退。
    /// </summary>
    public DragSession? ActiveDrag => _drag;

    /// <summary>
    /// <see cref="PetForm.Snapping"/> 期间的插值终点；其余形态下为 <see langword="null"/>。
    /// 上层用其初始化驱动位置的 <c>Spring</c> 目标。
    /// </summary>
    public PixelPoint? SnapTarget { get; private set; }

    /// <summary>
    /// 岛态向下拖离超过该距离（物理像素）才脱岛。
    /// 可随时改写：小猫拖到不同 DPI 缩放的显示器或系统缩放变化时，直接按新换算值更新即可，
    /// 无需重建状态机。
    /// </summary>
    public double DetachThresholdPixels
    {
        get => _detachThresholdPixels;
        set
        {
            NumericGuard.NonNegative(value, nameof(DetachThresholdPixels));
            _detachThresholdPixels = value;
        }
    }

    /// <summary>
    /// 开始拖拽会话。仅在 <see cref="PetForm.Free"/> 与 <see cref="PetForm.Islanded"/> 下有效。
    /// </summary>
    /// <param name="pointerPosition">按下时的指针位置（物理像素）。</param>
    /// <returns>是否建立了拖拽会话；<see cref="PetForm.Free"/> 下同时切换为 <see cref="PetForm.Dragging"/>。</returns>
    public bool BeginDrag(PixelPoint pointerPosition)
    {
        if (_drag is not null || Form is PetForm.Dragging or PetForm.Snapping)
        {
            return false;
        }

        _drag = new DragSession(Form, Position, pointerPosition);

        // 自由态直接跟手；岛态先保持停驻，等指针向下拖离超过阈值才脱岛，避免轻点即离开岛态。
        if (Form == PetForm.Free)
        {
            Form = PetForm.Dragging;
        }

        return true;
    }

    /// <summary>
    /// 拖拽中更新位置。
    /// </summary>
    /// <param name="pointerPosition">当前指针位置（物理像素）。</param>
    /// <param name="windowPosition">指针驱动的窗口左上角（物理像素），偏移量由调用方维护。</param>
    /// <returns>是否发生了形态切换（岛态脱岛转为 <see cref="PetForm.Dragging"/>）。</returns>
    public bool UpdateDrag(PixelPoint pointerPosition, PixelPoint windowPosition)
    {
        if (_drag is not DragSession session)
        {
            return false;
        }

        if (Form == PetForm.Islanded)
        {
            if (pointerPosition.Y - session.OriginPointer.Y <= _detachThresholdPixels)
            {
                return false;
            }

            Form = PetForm.Dragging;
            Position = windowPosition;
            return true;
        }

        if (Form != PetForm.Dragging)
        {
            return false;
        }

        Position = windowPosition;
        return false;
    }

    /// <summary>
    /// 释放拖拽。
    /// </summary>
    /// <param name="windowPosition">释放瞬间的窗口左上角（物理像素）。</param>
    /// <param name="evaluation">释放点对应的吸附评估结果，由调用方用 <see cref="SnapEvaluator"/> 计算得出。</param>
    /// <returns>是否发生了形态切换。</returns>
    public bool EndDrag(PixelPoint windowPosition, SnapEvaluation evaluation)
    {
        if (_drag is null)
        {
            return false;
        }

        if (Form == PetForm.Islanded)
        {
            // 岛态轻点后未拖离：保持岛态，仅将位置回正至吸附点。
            _drag = null;
            if (evaluation.FormsIsland)
            {
                Position = evaluation.Position;
            }

            return false;
        }

        if (Form != PetForm.Dragging)
        {
            return false;
        }

        if (evaluation.FormsIsland)
        {
            // 起点保留在释放点，由弹簧插值至吸附点；会话保留至收敛，中途按 Esc 仍可回退。
            Position = windowPosition;
            SnapTarget = evaluation.Position;
            Form = PetForm.Snapping;
            return true;
        }

        _drag = null;
        Position = evaluation.IsHit ? evaluation.Position : windowPosition;
        Form = PetForm.Free;
        return true;
    }

    /// <summary>
    /// 吸附弹簧收敛后调用，将 <see cref="PetForm.Snapping"/> 固化为 <see cref="PetForm.Islanded"/>。
    /// </summary>
    /// <returns>是否完成了固化。</returns>
    public bool CompleteSnap()
    {
        if (Form != PetForm.Snapping)
        {
            return false;
        }

        if (SnapTarget is PixelPoint target)
        {
            Position = target;
        }

        SnapTarget = null;
        _drag = null;
        Form = PetForm.Islanded;
        return true;
    }

    /// <summary>
    /// 取消拖拽（<c>Esc</c>），回退至拖拽前的形态与位置。拖拽与吸附过渡中均有效。
    /// </summary>
    /// <returns>是否发生回退。</returns>
    public bool CancelDrag()
    {
        if (_drag is not DragSession session)
        {
            return false;
        }

        _drag = null;
        SnapTarget = null;
        Form = session.OriginForm;
        Position = session.OriginPosition;
        return true;
    }

    /// <summary>
    /// 从配置恢复形态与位置，用于启动、显示器变化或重新开启宠物模块。
    /// </summary>
    /// <param name="form">目标形态，仅限终态 <see cref="PetForm.Free"/> 或 <see cref="PetForm.Islanded"/>。</param>
    /// <param name="position">窗口左上角（物理像素）。</param>
    public void Restore(PetForm form, PixelPoint position)
    {
        // 使用白名单而非黑名单，强制转换的未定义枚举值也予以拒绝。
        if (form is not (PetForm.Free or PetForm.Islanded))
        {
            throw new ArgumentOutOfRangeException(nameof(form), form, "只能恢复到终态 Free 或 Islanded。");
        }

        _drag = null;
        SnapTarget = null;
        Form = form;
        Position = position;
    }
}
