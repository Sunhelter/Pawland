namespace Pawland.Core.Forms;

/// <summary>小猫与灵动岛共享的实体形态（ADR-0002）。</summary>
public enum PetForm
{
    Free,
    Dragging,
    Snapping,
    Islanded,
}

/// <summary>一次拖拽会话的起点记录，用于取消时回退至拖拽前的形态与位置（ADR-0002）。</summary>
public readonly record struct DragSession(PetForm OriginForm, PixelPoint OriginPosition, PixelPoint OriginPointer);

/// <summary>
/// 形态状态机（ADR-0002）：管理桌面自由态与灵动岛态切换，以及拖拽会话与取消回退。
/// 吸附判定由外部通过 <see cref="SnapEvaluator"/> 计算后传入 <see cref="EndDrag"/>。
/// </summary>
public sealed class PetFormMachine
{
    public const double DefaultDetachThresholdDip = 24.0;

    private double _detachThresholdPixels;
    private DragSession? _drag;

    public PetFormMachine(PixelPoint initialPosition, double detachThresholdPixels = DefaultDetachThresholdDip)
    {
        NumericGuard.NonNegative(detachThresholdPixels, nameof(detachThresholdPixels));

        Position = initialPosition;
        DetachThresholdPixels = detachThresholdPixels;
    }

    public PetForm Form { get; private set; } = PetForm.Free;
    public PixelPoint Position { get; private set; }

    /// <summary>进行中的拖拽会话；在 <see cref="PetForm.Snapping"/> 期间仍保留以支持中途取消回退。</summary>
    public DragSession? ActiveDrag => _drag;

    /// <summary><see cref="PetForm.Snapping"/> 期间的弹簧插值终点；其余形态为 <see langword="null"/>。</summary>
    public PixelPoint? SnapTarget { get; private set; }

    public double DetachThresholdPixels
    {
        get => _detachThresholdPixels;
        set
        {
            NumericGuard.NonNegative(value, nameof(DetachThresholdPixels));
            _detachThresholdPixels = value;
        }
    }

    public bool BeginDrag(PixelPoint pointerPosition)
    {
        if (_drag is not null || Form is PetForm.Dragging or PetForm.Snapping)
        {
            return false;
        }

        _drag = new DragSession(Form, Position, pointerPosition);

        // 岛态先保持停驻，等向下拖离超过阈值再切换为拖拽中，避免轻点即脱离岛态。
        if (Form == PetForm.Free)
        {
            Form = PetForm.Dragging;
        }

        return true;
    }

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

    public bool EndDrag(PixelPoint windowPosition, SnapEvaluation evaluation)
    {
        if (_drag is null)
        {
            return false;
        }

        if (Form == PetForm.Islanded)
        {
            // 岛态轻点后未拖离：保持岛态，必要时回正至吸附点。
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
            // 起点留在释放点，会话保留至弹簧收敛，使过渡中途取消也可回退。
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

    public void Restore(PetForm form, PixelPoint position)
    {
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
