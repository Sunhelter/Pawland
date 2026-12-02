using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 收起态 AI 槽位的单源轮播状态机（ADR-0007）。纯逻辑，不内置定时器：
/// 由外部时钟调用 <see cref="Tick"/>，或由刷新完成事件调用 <see cref="OnProviderRefreshed"/>。
/// </summary>
/// <remarks>
/// 候选来源由快照列表与配置开关共同决定：被禁用的来源、没有快照的来源都不会被展示。
/// 当前展示源失效时回退到固定来源（若可用）或候选列表首项；全部不可用时回到空态。
/// </remarks>
public sealed class AiQuotaCarouselState
{
    private readonly AiQuotaSettings _settings;
    private AiQuotaProviderKind? _current;
    private DateTimeOffset? _switchedAt;

    /// <summary>构造轮播状态机。</summary>
    /// <param name="settings">AI 额度配置，读取时实时取值。</param>
    public AiQuotaCarouselState(AiQuotaSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    /// <summary>当前展示的来源；没有可用来源时为 <see langword="null"/>。</summary>
    public AiQuotaProviderKind? CurrentProvider => _current;

    /// <summary>最近一次切换的时刻；从未切换时为 <see langword="null"/>。</summary>
    public DateTimeOffset? SwitchedAt => _switchedAt;

    /// <summary>
    /// 刷新完成事件：默认「按最新更新切换」模式下切到刚刷新的来源，其余模式只做可用性回退。
    /// </summary>
    /// <param name="snapshots">当前已启用来源的快照。</param>
    /// <param name="provider">本次完成刷新的来源。</param>
    /// <param name="now">事件时刻。</param>
    /// <returns>事件处理后展示的来源。</returns>
    public AiQuotaProviderKind? OnProviderRefreshed(
        IReadOnlyList<AiQuotaSnapshot> snapshots,
        AiQuotaProviderKind provider,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        List<AiQuotaProviderKind> eligible = Eligible(snapshots);

        if (_settings.CarouselMode == AiQuotaCarouselMode.OnLatestRefresh && eligible.Contains(provider))
        {
            _current = provider;
            _switchedAt = now;
            return _current;
        }

        return Reconcile(eligible, now, advance: false);
    }

    /// <summary>
    /// 外部时钟推进：自定义间隔轮播模式下到点切到下一个来源，其余模式只做可用性回退。
    /// </summary>
    /// <param name="snapshots">当前已启用来源的快照。</param>
    /// <param name="now">当前时刻。</param>
    /// <returns>推进后展示的来源。</returns>
    public AiQuotaProviderKind? Tick(IReadOnlyList<AiQuotaSnapshot> snapshots, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        List<AiQuotaProviderKind> eligible = Eligible(snapshots);
        bool advance = _settings.CarouselMode == AiQuotaCarouselMode.Timed
            && (_switchedAt is not DateTimeOffset switched || now - switched >= Interval);

        return Reconcile(eligible, now, advance);
    }

    /// <summary>清空当前展示来源，供来源开关整体变化时重新选择。</summary>
    public void Reset()
    {
        _current = null;
        _switchedAt = null;
    }

    /// <summary>当前配置对应的轮播间隔，非法值由配置层裁剪后这里再兜一次底。</summary>
    private TimeSpan Interval => TimeSpan.FromSeconds(Math.Clamp(
        _settings.CarouselIntervalSeconds,
        AiQuotaSettings.MinCarouselIntervalSeconds,
        AiQuotaSettings.MaxCarouselIntervalSeconds));

    /// <summary>按快照顺序取「已启用且有快照」的来源，同一来源只保留一次。</summary>
    /// <param name="snapshots">当前快照列表。</param>
    private List<AiQuotaProviderKind> Eligible(IReadOnlyList<AiQuotaSnapshot> snapshots)
    {
        var eligible = new List<AiQuotaProviderKind>(snapshots.Count);

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot is not null
                && _settings.IsProviderEnabled(snapshot.Provider)
                && !eligible.Contains(snapshot.Provider))
            {
                eligible.Add(snapshot.Provider);
            }
        }

        return eligible;
    }

    /// <summary>回退或推进当前来源，并把切换时刻记到 <paramref name="now"/>。</summary>
    /// <param name="eligible">可用来源。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="advance">是否按轮播顺序推进到下一项。</param>
    private AiQuotaProviderKind? Reconcile(
        List<AiQuotaProviderKind> eligible,
        DateTimeOffset now,
        bool advance)
    {
        if (eligible.Count == 0)
        {
            _current = null;
            _switchedAt = null;
            return null;
        }

        // 固定来源一旦恢复可用就必须切回，不能因为当前展示源仍在候选里就一直停留。
        // 这样设置页实时改 FixedCarouselProvider 或把模式切到 Fixed 也能立即生效。
        AiQuotaProviderKind fixedProvider = _settings.FixedCarouselProvider;
        if (_settings.CarouselMode == AiQuotaCarouselMode.Fixed && eligible.Contains(fixedProvider))
        {
            if (_current != fixedProvider)
            {
                _current = fixedProvider;
                _switchedAt = now;
            }

            return _current;
        }

        if (_current is not AiQuotaProviderKind current || !eligible.Contains(current))
        {
            _current = eligible[0];
            _switchedAt = now;
            return _current;
        }

        if (advance && eligible.Count > 1)
        {
            int index = eligible.IndexOf(current);
            _current = eligible[(index + 1) % eligible.Count];
            _switchedAt = now;
        }

        return _current;
    }
}
