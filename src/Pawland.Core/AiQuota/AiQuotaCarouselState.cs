using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota;

/// <summary>收起态 AI 槽位的单源轮播状态机：候选由快照与配置开关决定，失效时回退固定来源或首项。</summary>
public sealed class AiQuotaCarouselState
{
    private readonly AiQuotaSettings _settings;
    private AiQuotaProviderKind? _current;
    private DateTimeOffset? _switchedAt;

    public AiQuotaCarouselState(AiQuotaSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    public AiQuotaProviderKind? CurrentProvider => _current;

    public DateTimeOffset? SwitchedAt => _switchedAt;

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

    public AiQuotaProviderKind? Tick(IReadOnlyList<AiQuotaSnapshot> snapshots, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        List<AiQuotaProviderKind> eligible = Eligible(snapshots);
        bool advance = _settings.CarouselMode == AiQuotaCarouselMode.Timed
            && (_switchedAt is not DateTimeOffset switched || now - switched >= Interval);

        return Reconcile(eligible, now, advance);
    }

    public void Reset()
    {
        _current = null;
        _switchedAt = null;
    }

    private TimeSpan Interval => TimeSpan.FromSeconds(Math.Clamp(
        _settings.CarouselIntervalSeconds,
        AiQuotaSettings.MinCarouselIntervalSeconds,
        AiQuotaSettings.MaxCarouselIntervalSeconds));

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
