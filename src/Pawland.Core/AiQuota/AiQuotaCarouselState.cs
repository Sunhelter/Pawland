using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 收起态用量槽位轮播状态机
/// </summary>
public sealed class AiQuotaCarouselState
{
    private readonly AiQuotaSettings _settings;
    private QuotaEntryKey? _current;
    private DateTimeOffset? _switchedAt;

    public AiQuotaCarouselState(AiQuotaSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
    }

    public QuotaEntryKey? CurrentEntry => _current;

    public AiQuotaProviderKind? CurrentProvider => _current?.Provider;

    public DateTimeOffset? SwitchedAt => _switchedAt;

    /// <summary>
    /// 在指定条目完成刷新后更新轮播目标
    /// </summary>
    public QuotaEntryKey? OnEntryRefreshed(
        IReadOnlyList<AiQuotaSnapshot> snapshots,
        QuotaEntryKey entry,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        QuotaEntryKey normalized = QuotaEntryKey.Create(entry.AccountId, entry.Provider);
        List<QuotaEntryKey> eligible = Eligible(snapshots);

        if (_settings.CarouselMode == AiQuotaCarouselMode.OnLatestRefresh && eligible.Contains(normalized))
        {
            _current = normalized;
            _switchedAt = now;
            return _current;
        }

        return Reconcile(eligible, now, advance: false);
    }

    public AiQuotaProviderKind? OnProviderRefreshed(
        IReadOnlyList<AiQuotaSnapshot> snapshots,
        AiQuotaProviderKind provider,
        DateTimeOffset now)
        => OnEntryRefreshed(
            snapshots,
            QuotaEntryKey.Create(QuotaEntryKey.DefaultAccountId, provider),
            now)?.Provider;

    /// <summary>
    /// 按当前策略推进并返回生效条目
    /// </summary>
    public QuotaEntryKey? TickEntry(IReadOnlyList<AiQuotaSnapshot> snapshots, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshots);

        List<QuotaEntryKey> eligible = Eligible(snapshots);
        bool advance = _settings.CarouselMode == AiQuotaCarouselMode.Timed
            && (_switchedAt is not DateTimeOffset switched || now - switched >= Interval);

        return Reconcile(eligible, now, advance);
    }

    public AiQuotaProviderKind? Tick(IReadOnlyList<AiQuotaSnapshot> snapshots, DateTimeOffset now)
        => TickEntry(snapshots, now)?.Provider;

    public void Reset()
    {
        _current = null;
        _switchedAt = null;
    }

    private TimeSpan Interval => TimeSpan.FromSeconds(Math.Clamp(
        _settings.CarouselIntervalSeconds,
        AiQuotaSettings.MinCarouselIntervalSeconds,
        AiQuotaSettings.MaxCarouselIntervalSeconds));

    private List<QuotaEntryKey> Eligible(IReadOnlyList<AiQuotaSnapshot> snapshots)
    {
        var eligible = new List<QuotaEntryKey>(snapshots.Count);

        foreach (AiQuotaSnapshot snapshot in snapshots)
        {
            if (snapshot is null)
            {
                continue;
            }

            QuotaEntryKey key = snapshot.EntryKey;
            if (_settings.IsEntryVisibleOnIsland(key) && !eligible.Contains(key))
            {
                eligible.Add(key);
            }
        }

        return eligible;
    }

    private QuotaEntryKey? Reconcile(
        List<QuotaEntryKey> eligible,
        DateTimeOffset now,
        bool advance)
    {
        if (eligible.Count == 0)
        {
            _current = null;
            _switchedAt = null;
            return null;
        }

        // 固定条目一旦恢复可用就立即切回，实时修改固定目标或切换至固定模式也会立即生效。
        if (_settings.CarouselMode == AiQuotaCarouselMode.Fixed
            && _settings.ResolveFixedCarouselEntry() is QuotaEntryKey fixedEntry
            && eligible.Contains(fixedEntry))
        {
            if (_current != fixedEntry)
            {
                _current = fixedEntry;
                _switchedAt = now;
            }

            return _current;
        }

        if (_current is not QuotaEntryKey current || !eligible.Contains(current))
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
