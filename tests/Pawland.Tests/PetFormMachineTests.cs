using Pawland.Core.Forms;

namespace Pawland.Tests;

/// <summary>
/// 形态状态机（ADR-0002）：全路径转换、岛态脱岛阈值与 <c>Esc</c> 取消回退。
/// </summary>
public sealed class PetFormMachineTests
{
    private static readonly PixelRect WorkArea = new(0.0, 0.0, 1920.0, 1040.0);
    private static readonly PixelSize WindowSize = new(200.0, 200.0);

    private static readonly PixelPoint FreeHome = new(1720.0, 840.0);
    private static readonly PixelPoint IslandHome = new(860.0, 0.0);

    [Fact]
    public void BeginDrag_FromFree_EntersDraggingAndRecordsOrigin()
    {
        var machine = new PetFormMachine(FreeHome);

        bool started = machine.BeginDrag(new PixelPoint(1750.0, 870.0));

        Assert.True(started);
        Assert.Equal(PetForm.Dragging, machine.Form);
        Assert.NotNull(machine.ActiveDrag);
        Assert.Equal(PetForm.Free, machine.ActiveDrag!.Value.OriginForm);
        Assert.Equal(FreeHome, machine.ActiveDrag!.Value.OriginPosition);
    }

    [Fact]
    public void UpdateDrag_FollowsWindowPosition()
    {
        var machine = new PetFormMachine(FreeHome);
        machine.BeginDrag(new PixelPoint(1750.0, 870.0));

        machine.UpdateDrag(new PixelPoint(1000.0, 500.0), new PixelPoint(970.0, 470.0));

        Assert.Equal(PetForm.Dragging, machine.Form);
        Assert.Equal(new PixelPoint(970.0, 470.0), machine.Position);
    }

    [Fact]
    public void EndDrag_WithTopSnap_EntersSnappingThenLandsAsIsland()
    {
        var machine = new PetFormMachine(FreeHome);
        machine.BeginDrag(new PixelPoint(1750.0, 870.0));
        machine.UpdateDrag(new PixelPoint(900.0, 180.0), new PixelPoint(860.0, 8.0));

        SnapEvaluation evaluation = SnapEvaluator.Evaluate(
            new PixelPoint(900.0, 20.0),
            new PixelRect(860.0, 8.0, WindowSize.Width, WindowSize.Height),
            WorkArea,
            SnapOptions.Default);

        bool changed = machine.EndDrag(new PixelPoint(860.0, 8.0), evaluation);

        Assert.True(changed);
        Assert.Equal(PetForm.Snapping, machine.Form);

        // 起点必须留在释放点，交给弹簧插值，而不是直接跳到位。
        Assert.Equal(new PixelPoint(860.0, 8.0), machine.Position);
        Assert.True(machine.SnapTarget.HasValue);
        Assert.Equal(IslandHome, machine.SnapTarget.Value);

        Assert.True(machine.CompleteSnap());
        Assert.Equal(PetForm.Islanded, machine.Form);
        Assert.Equal(IslandHome, machine.Position);
        Assert.Null(machine.SnapTarget);
        Assert.Null(machine.ActiveDrag);
    }

    [Fact]
    public void EndDrag_WithoutSnap_ReturnsToFree()
    {
        var machine = new PetFormMachine(FreeHome);
        machine.BeginDrag(new PixelPoint(1750.0, 870.0));

        var releasePosition = new PixelPoint(960.0, 480.0);
        SnapEvaluation evaluation = SnapEvaluator.Evaluate(
            releasePosition,
            new PixelRect(releasePosition.X, releasePosition.Y, WindowSize.Width, WindowSize.Height),
            WorkArea,
            SnapOptions.Default);

        Assert.False(evaluation.IsHit);

        bool changed = machine.EndDrag(releasePosition, evaluation);

        Assert.True(changed);
        Assert.Equal(PetForm.Free, machine.Form);
        Assert.Equal(releasePosition, machine.Position);
        Assert.Null(machine.ActiveDrag);
    }

    [Fact]
    public void EndDrag_HittingSideEdge_AlignsVerticallyWithoutFormChange()
    {
        var machine = new PetFormMachine(FreeHome);
        machine.BeginDrag(new PixelPoint(1750.0, 870.0));

        var releasePosition = new PixelPoint(6.0, 600.0);
        SnapEvaluation evaluation = SnapEvaluator.Evaluate(
            releasePosition,
            new PixelRect(releasePosition.X, releasePosition.Y, WindowSize.Width, WindowSize.Height),
            WorkArea,
            SnapOptions.Default);

        Assert.Equal(SnapEdges.Left, evaluation.Edge);

        bool changed = machine.EndDrag(releasePosition, evaluation);

        Assert.True(changed);
        Assert.Equal(PetForm.Free, machine.Form);
        Assert.Equal(new PixelPoint(0.0, 600.0), machine.Position);
    }

    [Fact]
    public void Islanded_SmallDownwardDrag_StaysIslanded()
    {
        PetFormMachine machine = CreateIslanded();

        Assert.True(machine.BeginDrag(new PixelPoint(900.0, 20.0)));
        Assert.Equal(PetForm.Islanded, machine.Form);

        // 阈值 24：拖 10 像素还不算脱岛，岛体位置保持不动。
        bool changed = machine.UpdateDrag(new PixelPoint(900.0, 30.0), new PixelPoint(860.0, 10.0));

        Assert.False(changed);
        Assert.Equal(PetForm.Islanded, machine.Form);
        Assert.Equal(IslandHome, machine.Position);
    }

    [Fact]
    public void Islanded_DragBeyondThreshold_DetachesToDragging()
    {
        PetFormMachine machine = CreateIslanded();
        machine.BeginDrag(new PixelPoint(900.0, 20.0));

        bool changed = machine.UpdateDrag(new PixelPoint(900.0, 60.0), new PixelPoint(860.0, 40.0));

        Assert.True(changed);
        Assert.Equal(PetForm.Dragging, machine.Form);
        Assert.Equal(new PixelPoint(860.0, 40.0), machine.Position);
    }

    [Fact]
    public void Islanded_DragExactlyAtThreshold_StaysIslanded()
    {
        PetFormMachine machine = CreateIslanded();
        machine.BeginDrag(new PixelPoint(900.0, 20.0));

        // 阈值 24：位移正好等于阈值仍算在岛内，规则是「超过」才脱岛。
        bool changed = machine.UpdateDrag(new PixelPoint(900.0, 44.0), new PixelPoint(860.0, 24.0));

        Assert.False(changed);
        Assert.Equal(PetForm.Islanded, machine.Form);
        Assert.Equal(IslandHome, machine.Position);
    }

    [Fact]
    public void Islanded_DragJustOverThreshold_Detaches()
    {
        PetFormMachine machine = CreateIslanded();
        machine.BeginDrag(new PixelPoint(900.0, 20.0));

        bool changed = machine.UpdateDrag(new PixelPoint(900.0, 44.1), new PixelPoint(860.0, 24.1));

        Assert.True(changed);
        Assert.Equal(PetForm.Dragging, machine.Form);
    }

    [Fact]
    public void DetachThresholdPixels_CanBeUpdatedAtRuntime()
    {
        // 换到不同 DPI 的显示器时按新换算值改写，不重建状态机。
        PetFormMachine machine = CreateIslanded();
        machine.DetachThresholdPixels = 8.0;

        machine.BeginDrag(new PixelPoint(900.0, 20.0));
        bool changed = machine.UpdateDrag(new PixelPoint(900.0, 40.0), new PixelPoint(860.0, 20.0));

        Assert.True(changed);
        Assert.Equal(PetForm.Dragging, machine.Form);
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void DetachThresholdPixels_RejectsInvalidValue(double value)
    {
        var machine = new PetFormMachine(FreeHome);

        Assert.Throws<ArgumentOutOfRangeException>(() => { machine.DetachThresholdPixels = value; });
    }

    [Fact]
    public void Islanded_DetachThenReleaseOnTopEdge_ReturnsToIsland()
    {
        PetFormMachine machine = CreateIslanded();
        machine.BeginDrag(new PixelPoint(900.0, 20.0));
        machine.UpdateDrag(new PixelPoint(900.0, 200.0), new PixelPoint(860.0, 180.0));

        Assert.Equal(PetForm.Dragging, machine.Form);

        SnapEvaluation evaluation = SnapEvaluator.Evaluate(
            new PixelPoint(900.0, 4.0),
            new PixelRect(860.0, 4.0, WindowSize.Width, WindowSize.Height),
            WorkArea,
            SnapOptions.Default);

        Assert.True(machine.EndDrag(new PixelPoint(860.0, 4.0), evaluation));
        Assert.Equal(PetForm.Snapping, machine.Form);

        Assert.True(machine.CompleteSnap());
        Assert.Equal(PetForm.Islanded, machine.Form);
        Assert.Equal(IslandHome, machine.Position);
    }

    [Fact]
    public void Islanded_DetachThenReleaseAway_ReturnsToFree()
    {
        PetFormMachine machine = CreateIslanded();
        machine.BeginDrag(new PixelPoint(900.0, 20.0));
        machine.UpdateDrag(new PixelPoint(900.0, 200.0), new PixelPoint(860.0, 180.0));

        var releasePosition = new PixelPoint(960.0, 480.0);
        SnapEvaluation evaluation = SnapEvaluator.Evaluate(
            releasePosition,
            new PixelRect(releasePosition.X, releasePosition.Y, WindowSize.Width, WindowSize.Height),
            WorkArea,
            SnapOptions.Default);

        Assert.True(machine.EndDrag(releasePosition, evaluation));
        Assert.Equal(PetForm.Free, machine.Form);
        Assert.Equal(releasePosition, machine.Position);
    }

    [Fact]
    public void Islanded_PressAndReleaseWithoutDetach_StaysIslanded()
    {
        PetFormMachine machine = CreateIslanded();
        machine.BeginDrag(new PixelPoint(900.0, 20.0));

        SnapEvaluation evaluation = SnapEvaluator.Evaluate(
            new PixelPoint(900.0, 20.0),
            new PixelRect(IslandHome.X, IslandHome.Y, WindowSize.Width, WindowSize.Height),
            WorkArea,
            SnapOptions.Default);

        bool changed = machine.EndDrag(IslandHome, evaluation);

        Assert.False(changed);
        Assert.Equal(PetForm.Islanded, machine.Form);
        Assert.Equal(IslandHome, machine.Position);
        Assert.Null(machine.ActiveDrag);
    }

    [Fact]
    public void Cancel_FromDragging_RestoresFreeOrigin()
    {
        var machine = new PetFormMachine(FreeHome);
        machine.BeginDrag(new PixelPoint(1750.0, 870.0));
        machine.UpdateDrag(new PixelPoint(400.0, 300.0), new PixelPoint(370.0, 270.0));

        Assert.True(machine.CancelDrag());

        Assert.Equal(PetForm.Free, machine.Form);
        Assert.Equal(FreeHome, machine.Position);
        Assert.Null(machine.ActiveDrag);
    }

    [Fact]
    public void Cancel_AfterDetachingFromIsland_RestoresIslandOrigin()
    {
        PetFormMachine machine = CreateIslanded();
        machine.BeginDrag(new PixelPoint(900.0, 20.0));
        machine.UpdateDrag(new PixelPoint(900.0, 200.0), new PixelPoint(860.0, 180.0));

        Assert.True(machine.CancelDrag());

        Assert.Equal(PetForm.Islanded, machine.Form);
        Assert.Equal(IslandHome, machine.Position);
    }

    [Fact]
    public void Cancel_DuringSnapping_RestoresOrigin()
    {
        var machine = new PetFormMachine(FreeHome);
        machine.BeginDrag(new PixelPoint(1750.0, 870.0));

        SnapEvaluation evaluation = SnapEvaluator.Evaluate(
            new PixelPoint(900.0, 20.0),
            new PixelRect(860.0, 8.0, WindowSize.Width, WindowSize.Height),
            WorkArea,
            SnapOptions.Default);

        machine.EndDrag(new PixelPoint(860.0, 8.0), evaluation);
        Assert.Equal(PetForm.Snapping, machine.Form);

        // 吸附过渡中途按 Esc 也要能退回，不能只认 Dragging。
        Assert.True(machine.CancelDrag());
        Assert.Equal(PetForm.Free, machine.Form);
        Assert.Equal(FreeHome, machine.Position);
        Assert.Null(machine.SnapTarget);
    }

    [Fact]
    public void Cancel_WithoutDragSession_IsIgnored()
    {
        var machine = new PetFormMachine(FreeHome);

        Assert.False(machine.CancelDrag());
        Assert.Equal(PetForm.Free, machine.Form);
    }

    [Fact]
    public void BeginDrag_DuringSnapping_IsRejected()
    {
        var machine = new PetFormMachine(FreeHome);
        machine.BeginDrag(new PixelPoint(1750.0, 870.0));

        SnapEvaluation evaluation = SnapEvaluator.Evaluate(
            new PixelPoint(900.0, 20.0),
            new PixelRect(860.0, 8.0, WindowSize.Width, WindowSize.Height),
            WorkArea,
            SnapOptions.Default);

        machine.EndDrag(new PixelPoint(860.0, 8.0), evaluation);

        Assert.False(machine.BeginDrag(new PixelPoint(870.0, 10.0)));
        Assert.Equal(PetForm.Snapping, machine.Form);
    }

    [Fact]
    public void CompleteSnap_WhenNotSnapping_ReturnsFalse()
    {
        var machine = new PetFormMachine(FreeHome);

        Assert.False(machine.CompleteSnap());
        Assert.Equal(PetForm.Free, machine.Form);
    }

    [Fact]
    public void EndDrag_WithoutDragSession_ReturnsFalse()
    {
        var machine = new PetFormMachine(FreeHome);

        Assert.False(machine.EndDrag(FreeHome, SnapEvaluation.Miss));
        Assert.Equal(PetForm.Free, machine.Form);
    }

    [Fact]
    public void Restore_SetsFormAndPosition()
    {
        var machine = new PetFormMachine(FreeHome);

        machine.Restore(PetForm.Islanded, IslandHome);

        Assert.Equal(PetForm.Islanded, machine.Form);
        Assert.Equal(IslandHome, machine.Position);
        Assert.Null(machine.ActiveDrag);
    }

    [Theory]
    [InlineData(PetForm.Dragging)]
    [InlineData(PetForm.Snapping)]
    public void Restore_WithTransientForm_Throws(PetForm form)
    {
        var machine = new PetFormMachine(FreeHome);

        Assert.Throws<ArgumentOutOfRangeException>(() => machine.Restore(form, FreeHome));
    }

    [Fact]
    public void Restore_WithUndefinedForm_Throws()
    {
        var machine = new PetFormMachine(FreeHome);

        // 强制转换出来的非法枚举值也必须拦下，不得写入 Form。
        Assert.Throws<ArgumentOutOfRangeException>(() => machine.Restore((PetForm)999, FreeHome));
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Constructor_WithInvalidDetachThreshold_Throws(double value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PetFormMachine(FreeHome, value));
    }

    /// <summary>构造一个已吸附在主屏顶边中央的岛态实例。</summary>
    private static PetFormMachine CreateIslanded()
    {
        var machine = new PetFormMachine(FreeHome);
        machine.Restore(PetForm.Islanded, IslandHome);

        return machine;
    }
}
