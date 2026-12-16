using Pawland.Core.Settings;

namespace Pawland.Core.Forms;

/// <summary>
/// 鼠标穿透状态判定结果
/// </summary>
public readonly record struct ClickThroughDecision(
    bool PassThrough,
    bool FadeVisual,
    bool ShouldOpenFlyout,
    bool NeedsDwellTimer);

/// <summary>
/// 灵动岛鼠标穿透与唤醒状态机
/// </summary>
public sealed class ClickThroughGate
{
    private bool _awakened;
    private TimeSpan? _dwellStartedAt;

    public bool IsAwakened => _awakened;

    public void Reset()
    {
        _awakened = false;
        _dwellStartedAt = null;
    }

    public ClickThroughDecision Evaluate(
        IslandInteractionMode mode,
        bool cursorOverIsland,
        bool cursorOverFlyout,
        bool modifierPressed,
        bool isDragging,
        bool flyoutOpen,
        bool pointerButtonPressed,
        TimeSpan now,
        TimeSpan dwellThreshold)
    {
        if (mode != IslandInteractionMode.ClickThrough)
        {
            Reset();
            return new ClickThroughDecision(
                PassThrough: false,
                FadeVisual: false,
                ShouldOpenFlyout: false,
                NeedsDwellTimer: false);
        }

        if (_awakened)
        {
            if (isDragging || flyoutOpen || cursorOverIsland || cursorOverFlyout)
            {
                return new ClickThroughDecision(
                    PassThrough: false,
                    FadeVisual: false,
                    ShouldOpenFlyout: false,
                    NeedsDwellTimer: false);
            }

            _awakened = false;
            _dwellStartedAt = null;
            return new ClickThroughDecision(
                PassThrough: true,
                FadeVisual: false,
                ShouldOpenFlyout: false,
                NeedsDwellTimer: false);
        }

        if (!cursorOverIsland)
        {
            _dwellStartedAt = null;
            return new ClickThroughDecision(
                PassThrough: true,
                FadeVisual: false,
                ShouldOpenFlyout: false,
                NeedsDwellTimer: false);
        }

        if (modifierPressed)
        {
            _awakened = true;
            _dwellStartedAt = null;
            return new ClickThroughDecision(
                PassThrough: false,
                FadeVisual: false,
                ShouldOpenFlyout: !pointerButtonPressed,
                NeedsDwellTimer: false);
        }

        // 穿透态下点击后方窗口时重置停留计时，避免正常操作浏览器标签时误弹卡片。
        if (pointerButtonPressed)
        {
            _dwellStartedAt = now;
            return new ClickThroughDecision(
                PassThrough: true,
                FadeVisual: true,
                ShouldOpenFlyout: false,
                NeedsDwellTimer: true);
        }

        TimeSpan effectiveThreshold = dwellThreshold < TimeSpan.Zero ? TimeSpan.Zero : dwellThreshold;
        _dwellStartedAt ??= now;

        if (now - _dwellStartedAt.Value >= effectiveThreshold)
        {
            _awakened = true;
            _dwellStartedAt = null;
            return new ClickThroughDecision(
                PassThrough: false,
                FadeVisual: false,
                ShouldOpenFlyout: true,
                NeedsDwellTimer: false);
        }

        return new ClickThroughDecision(
            PassThrough: true,
            FadeVisual: true,
            ShouldOpenFlyout: false,
            NeedsDwellTimer: true);
    }
}
