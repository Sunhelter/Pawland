namespace Pawland.Core.Location;

/// <summary>
/// 当前城市唯一真源契约
/// </summary>
public interface ICurrentPlaceService
{
    LocationPlace? Current { get; }
    PlaceOrigin Origin { get; }
    DateTimeOffset? ResolvedAt { get; }
    bool IsStale { get; }

    // 可能在后台线程触发。
    event EventHandler? Changed;

    void ApplyManual(LocationPlace place);
    void ApplyAutoLocation(LocationPlace place);

    /// <summary>
    /// 清除自动定位确定时刻
    /// </summary>
    void InvalidateAutoLocation();
}

/// <summary>
/// 当前城市唯一真源
/// </summary>
public sealed class CurrentPlaceService : ICurrentPlaceService
{
    public static readonly TimeSpan AutoLocationLifetime = TimeSpan.FromHours(6);

    private readonly Lock _gate = new();
    private readonly Action<LocationPlace, PlaceOrigin, DateTimeOffset?>? _persist;
    private readonly Func<DateTimeOffset> _clock;

    private LocationPlace? _current;
    private PlaceOrigin _origin;
    private DateTimeOffset? _resolvedAt;

    public CurrentPlaceService(
        LocationPlace? initialPlace,
        PlaceOrigin initialOrigin,
        DateTimeOffset? initialResolvedAt,
        Action<LocationPlace, PlaceOrigin, DateTimeOffset?>? persist = null,
        Func<DateTimeOffset>? clock = null)
    {
        _current = initialPlace;
        _origin = initialPlace is null ? PlaceOrigin.None : initialOrigin;
        _resolvedAt = initialPlace is null ? null : initialResolvedAt;
        _persist = persist;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public LocationPlace? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public PlaceOrigin Origin
    {
        get
        {
            lock (_gate)
            {
                return _origin;
            }
        }
    }

    public DateTimeOffset? ResolvedAt
    {
        get
        {
            lock (_gate)
            {
                return _resolvedAt;
            }
        }
    }

    public bool IsStale
    {
        get
        {
            lock (_gate)
            {
                return IsStaleLocked();
            }
        }
    }

    public event EventHandler? Changed;

    public void ApplyManual(LocationPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        Apply(place, PlaceOrigin.Manual);
    }

    public void ApplyAutoLocation(LocationPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        Apply(place, PlaceOrigin.Auto);
    }

    public void InvalidateAutoLocation()
    {
        LocationPlace? place;

        lock (_gate)
        {
            if (_origin != PlaceOrigin.Auto || _resolvedAt is null)
            {
                return;
            }

            _resolvedAt = null;
            place = _current;
        }

        // 城市本身未变，不触发 Changed，仅通知持久化侧同步清除确定时刻。
        if (place is not null)
        {
            _persist?.Invoke(place, PlaceOrigin.Auto, null);
        }
    }

    private void Apply(LocationPlace place, PlaceOrigin origin)
    {
        DateTimeOffset resolvedAt = _clock();

        lock (_gate)
        {
            _current = place;
            _origin = origin;
            _resolvedAt = resolvedAt;
        }

        // 先更新内存再写盘：写盘失败不影响本次会话使用的城市。
        _persist?.Invoke(place, origin, resolvedAt);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private bool IsStaleLocked()
    {
        if (_origin != PlaceOrigin.Auto)
        {
            return false;
        }

        if (_resolvedAt is not DateTimeOffset resolvedAt)
        {
            return true;
        }

        TimeSpan age = _clock() - resolvedAt;
        return age < TimeSpan.Zero || age >= AutoLocationLifetime;
    }
}
