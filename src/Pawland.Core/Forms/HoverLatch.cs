namespace Pawland.Core.Forms;

/// <summary>
/// 悬停迟滞：指针离开胶囊后不立刻收起展开卡片，留一段宽限时间给「胶囊 → 卡片」的移动（ADR-0006）。
/// </summary>
/// <remarks>
/// <para>两块窗口各自独立，指针从胶囊移向卡片时会先经过一段什么都不盖住的桌面区域，
/// 直接按 <c>MouseLeave</c> 收起会导致卡片刚移进去就消失，因此用宽限计时覆盖这段空档。</para>
/// <para>时钟由调用方注入（<see cref="TimeSpan"/> 时间戳），不含计时器与 WPF 依赖，
/// 可以在单元测试里直接推进时间验证判定。</para>
/// </remarks>
public sealed class HoverLatch
{
    /// <summary>默认宽限时间，180 毫秒。够指针从胶囊移到卡片，又不会让人觉得收起很迟钝。</summary>
    public static readonly TimeSpan DefaultGracePeriod = TimeSpan.FromMilliseconds(180);

    private readonly TimeSpan _gracePeriod;

    private TimeSpan? _leaveTimestamp;

    /// <summary>初始化悬停迟滞状态机。</summary>
    /// <param name="gracePeriod">离开后的宽限时间，必须为非负；传 <see cref="TimeSpan.Zero"/> 表示离开即收起。</param>
    public HoverLatch(TimeSpan? gracePeriod = null)
    {
        TimeSpan value = gracePeriod ?? DefaultGracePeriod;
        ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero, nameof(gracePeriod));

        _gracePeriod = value;
    }

    /// <summary>指针离开后的宽限时间。</summary>
    public TimeSpan GracePeriod => _gracePeriod;

    /// <summary>指针当前是否停留在胶囊或卡片上。</summary>
    public bool IsPointerInside { get; private set; }

    /// <summary>是否处于「已离开、等待宽限到期」的状态。</summary>
    public bool IsAwaitingDismiss => !IsPointerInside && _leaveTimestamp is not null;

    /// <summary>指针进入胶囊或卡片：取消待收起状态，并清除上次离开时间戳。</summary>
    public void NotifyPointerInside() => Mark(true, timestamp: null);

    /// <summary>指针离开两块窗口：开始计时。</summary>
    /// <param name="timestamp">当前时间戳，与 <see cref="ShouldDismiss"/> 使用同一时间基准。</param>
    public void NotifyPointerOutside(TimeSpan timestamp)
    {
        if (!IsPointerInside && _leaveTimestamp is not null)
        {
            // 已处于宽限期：保留最早的离开时刻，防止轮询重复重置计时导致无法收起。
            return;
        }

        Mark(false, timestamp);
    }

    /// <summary>重置悬停与宽限计时状态，用于卡片收起后重新初始化。</summary>
    public void Reset() => Mark(false, timestamp: null);

    /// <summary>
    /// 判断宽限是否已到期、应当收起卡片。
    /// </summary>
    /// <param name="timestamp">当前时间戳，与 <see cref="NotifyPointerOutside"/> 使用同一时间基准。</param>
    /// <returns>指针不在两块窗口上且已超过宽限时间时返回 <see langword="true"/>。</returns>
    public bool ShouldDismiss(TimeSpan timestamp)
    {
        if (IsPointerInside || _leaveTimestamp is not TimeSpan leave)
        {
            return false;
        }

        TimeSpan elapsed = timestamp - leave;

        // 时间基准回退（如测试传入更早的时间戳）时不依据负数触发收起。
        return elapsed >= _gracePeriod && elapsed >= TimeSpan.Zero;
    }

    /// <summary>更新指针位置状态；<paramref name="timestamp"/> 为空表示清除宽限计时。</summary>
    /// <param name="inside">指针是否在胶囊或卡片上。</param>
    /// <param name="timestamp">离开时间戳，仅在 <paramref name="inside"/> 为 <see langword="false"/> 时有效。</param>
    private void Mark(bool inside, TimeSpan? timestamp)
    {
        IsPointerInside = inside;
        _leaveTimestamp = inside ? null : timestamp;
    }
}
