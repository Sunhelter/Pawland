using Pawland.Core.Forms;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 灵动岛鼠标穿透与唤醒状态机测试
/// </summary>
public sealed class ClickThroughGateTests
{
    private static readonly TimeSpan Dwell = TimeSpan.FromSeconds(1.5);

    [Fact]
    public void DirectMode_NeverPassesThroughOrFades()
    {
        var gate = new ClickThroughGate();

        ClickThroughDecision decision = gate.Evaluate(
            IslandInteractionMode.Direct,
            cursorOverIsland: true,
            cursorOverFlyout: false,
            modifierPressed: false,
            isDragging: false,
            flyoutOpen: false,
            pointerButtonPressed: false,
            now: TimeSpan.FromSeconds(5),
            dwellThreshold: Dwell);

        Assert.False(decision.PassThrough);
        Assert.False(decision.FadeVisual);
        Assert.False(decision.ShouldOpenFlyout);
        Assert.False(decision.NeedsDwellTimer);
        Assert.False(gate.IsAwakened);
    }

    [Fact]
    public void ClickThroughMode_CursorOutside_PassesThroughWithoutFadeOrTimer()
    {
        var gate = new ClickThroughGate();

        ClickThroughDecision decision = gate.Evaluate(
            IslandInteractionMode.ClickThrough,
            cursorOverIsland: false,
            cursorOverFlyout: false,
            modifierPressed: false,
            isDragging: false,
            flyoutOpen: false,
            pointerButtonPressed: false,
            now: TimeSpan.Zero,
            dwellThreshold: Dwell);

        Assert.True(decision.PassThrough);
        Assert.False(decision.FadeVisual);
        Assert.False(decision.ShouldOpenFlyout);
        Assert.False(decision.NeedsDwellTimer);
    }

    [Fact]
    public void ClickThroughMode_HoverDwell_FadesThenWakesAndReturnsOnExit()
    {
        var gate = new ClickThroughGate();

        ClickThroughDecision entered = gate.Evaluate(
            IslandInteractionMode.ClickThrough,
            cursorOverIsland: true,
            cursorOverFlyout: false,
            modifierPressed: false,
            isDragging: false,
            flyoutOpen: false,
            pointerButtonPressed: false,
            now: TimeSpan.FromSeconds(1.0),
            dwellThreshold: Dwell);

        Assert.True(entered.PassThrough);
        Assert.True(entered.FadeVisual);
        Assert.False(entered.ShouldOpenFlyout);
        Assert.True(entered.NeedsDwellTimer);

        ClickThroughDecision woke = gate.Evaluate(
            IslandInteractionMode.ClickThrough,
            cursorOverIsland: true,
            cursorOverFlyout: false,
            modifierPressed: false,
            isDragging: false,
            flyoutOpen: false,
            pointerButtonPressed: false,
            now: TimeSpan.FromSeconds(2.5),
            dwellThreshold: Dwell);

        Assert.False(woke.PassThrough);
        Assert.False(woke.FadeVisual);
        Assert.True(woke.ShouldOpenFlyout);
        Assert.False(woke.NeedsDwellTimer);
        Assert.True(gate.IsAwakened);

        // 卡片展开期间移到卡片上应继续保持交互态。
        ClickThroughDecision onFlyout = gate.Evaluate(
            IslandInteractionMode.ClickThrough,
            cursorOverIsland: false,
            cursorOverFlyout: true,
            modifierPressed: false,
            isDragging: false,
            flyoutOpen: true,
            pointerButtonPressed: false,
            now: TimeSpan.FromSeconds(3.0),
            dwellThreshold: Dwell);

        Assert.False(onFlyout.PassThrough);
        Assert.False(onFlyout.ShouldOpenFlyout);

        // 离开灵动岛且卡片关闭后回到穿透态。
        ClickThroughDecision left = gate.Evaluate(
            IslandInteractionMode.ClickThrough,
            cursorOverIsland: false,
            cursorOverFlyout: false,
            modifierPressed: false,
            isDragging: false,
            flyoutOpen: false,
            pointerButtonPressed: false,
            now: TimeSpan.FromSeconds(3.5),
            dwellThreshold: Dwell);

        Assert.True(left.PassThrough);
        Assert.False(left.FadeVisual);
        Assert.False(gate.IsAwakened);
    }

    [Fact]
    public void ClickThroughMode_PointerClickWhileDwelling_ResetsDwellTimer()
    {
        var gate = new ClickThroughGate();

        _ = gate.Evaluate(
            IslandInteractionMode.ClickThrough,
            cursorOverIsland: true,
            cursorOverFlyout: false,
            modifierPressed: false,
            isDragging: false,
            flyoutOpen: false,
            pointerButtonPressed: false,
            now: TimeSpan.FromSeconds(1.0),
            dwellThreshold: Dwell);

        // 在 2.2 秒时点击后方窗口，停留计时应被重置。
        ClickThroughDecision clicked = gate.Evaluate(
            IslandInteractionMode.ClickThrough,
            cursorOverIsland: true,
            cursorOverFlyout: false,
            modifierPressed: false,
            isDragging: false,
            flyoutOpen: false,
            pointerButtonPressed: true,
            now: TimeSpan.FromSeconds(2.2),
            dwellThreshold: Dwell);

        Assert.True(clicked.PassThrough);
        Assert.True(clicked.FadeVisual);

        ClickThroughDecision afterReset = gate.Evaluate(
            IslandInteractionMode.ClickThrough,
            cursorOverIsland: true,
            cursorOverFlyout: false,
            modifierPressed: false,
            isDragging: false,
            flyoutOpen: false,
            pointerButtonPressed: false,
            now: TimeSpan.FromSeconds(3.0),
            dwellThreshold: Dwell);

        Assert.True(afterReset.PassThrough);
        Assert.False(afterReset.ShouldOpenFlyout);
    }

    [Fact]
    public void ClickThroughMode_ModifierHeld_WakesImmediatelyAndSurvivesDrag()
    {
        var gate = new ClickThroughGate();

        ClickThroughDecision altWake = gate.Evaluate(
            IslandInteractionMode.ClickThrough,
            cursorOverIsland: true,
            cursorOverFlyout: false,
            modifierPressed: true,
            isDragging: false,
            flyoutOpen: false,
            pointerButtonPressed: false,
            now: TimeSpan.FromSeconds(1.0),
            dwellThreshold: Dwell);

        Assert.False(altWake.PassThrough);
        Assert.False(altWake.FadeVisual);
        Assert.True(altWake.ShouldOpenFlyout);
        Assert.True(gate.IsAwakened);

        // 拖拽中途松开 Alt 仍保持非穿透，直到拖拽结束且移出窗口。
        ClickThroughDecision dragging = gate.Evaluate(
            IslandInteractionMode.ClickThrough,
            cursorOverIsland: false,
            cursorOverFlyout: false,
            modifierPressed: false,
            isDragging: true,
            flyoutOpen: false,
            pointerButtonPressed: true,
            now: TimeSpan.FromSeconds(1.5),
            dwellThreshold: Dwell);

        Assert.False(dragging.PassThrough);
        Assert.True(gate.IsAwakened);
    }

    [Fact]
    public void IslandSettings_NormalizesInteractionModeAndHoverWakeSeconds()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"pawland-clickthrough-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new JsonSettingsStore(Path.Combine(tempDir, "settings.json"));

            var defaults = PawlandSettings.CreateDefault();
            Assert.Equal(IslandInteractionMode.ClickThrough, defaults.Island.InteractionMode);
            Assert.Equal(1.5, defaults.Island.HoverWakeSeconds);
            Assert.Equal(IslandSettings.DefaultHoverWakeSeconds, defaults.Island.HoverWakeSeconds);

            defaults.Island.InteractionMode = (IslandInteractionMode)99;
            defaults.Island.HoverWakeSeconds = 1.74;
            store.Save(defaults);
            PawlandSettings normalized = store.Load();

            Assert.Equal(IslandInteractionMode.ClickThrough, normalized.Island.InteractionMode);
            Assert.Equal(1.5, normalized.Island.HoverWakeSeconds);

            normalized.Island.InteractionMode = IslandInteractionMode.Direct;
            normalized.Island.HoverWakeSeconds = 12.0;
            store.Save(normalized);
            PawlandSettings clamped = store.Load();

            Assert.Equal(IslandInteractionMode.Direct, clamped.Island.InteractionMode);
            Assert.Equal(IslandSettings.MaxHoverWakeSeconds, clamped.Island.HoverWakeSeconds);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Theory]
    [InlineData(IslandAppearance.FloatingIsland, 20.0, true, true, CapsuleSlot.Logo)]
    [InlineData(IslandAppearance.FloatingIsland, 45.0, true, true, CapsuleSlot.Weather)]
    [InlineData(IslandAppearance.FloatingIsland, 127.0, true, true, CapsuleSlot.Weather)]
    [InlineData(IslandAppearance.FloatingIsland, 128.0, true, true, CapsuleSlot.AiQuota)]
    [InlineData(IslandAppearance.NotchAttached, 28.0, true, true, CapsuleSlot.Logo)]
    [InlineData(IslandAppearance.NotchAttached, 55.0, true, true, CapsuleSlot.Weather)]
    [InlineData(IslandAppearance.NotchAttached, 136.0, true, true, CapsuleSlot.AiQuota)]
    [InlineData(IslandAppearance.FloatingIsland, 60.0, false, true, CapsuleSlot.AiQuota)]
    [InlineData(IslandAppearance.FloatingIsland, 160.0, true, false, CapsuleSlot.Weather)]
    [InlineData(IslandAppearance.FloatingIsland, 60.0, false, false, CapsuleSlot.Logo)]
    [InlineData(IslandAppearance.FloatingIsland, double.NaN, true, true, CapsuleSlot.Logo)]
    public void CapsuleLayout_SlotAt_MapsHorizontalPositionToSlot(
        IslandAppearance appearance,
        double localXDip,
        bool weatherEnabled,
        bool quotaEnabled,
        CapsuleSlot expected)
    {
        Assert.Equal(expected, CapsuleLayout.SlotAt(localXDip, appearance, weatherEnabled, quotaEnabled));
    }
}
