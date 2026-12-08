namespace Pawland.Core.Location;

/// <summary>
/// 当前城市的进程内唯一真源（ADR-0007）：持有位置、来源与确定时刻，并在变化时通知订阅方。
/// </summary>
/// <remarks>
/// <para>本类不读写配置文件：初始值由调用方从配置读出，变化经 <c>persist</c> 回调交给宿主写盘，
/// 因此可以在没有文件系统的环境里直接单元测试。</para>
/// <para>所有状态都在同一把锁内读写，自动探测在后台线程写入时不会与界面读取互相踩踏。</para>
/// </remarks>
public sealed class CurrentPlaceService : ICurrentPlaceService
{
    /// <summary>自动定位结果的有效期，超过后允许重新探测。</summary>
    public static readonly TimeSpan AutoLocationLifetime = TimeSpan.FromHours(6);

    private readonly Lock _gate = new();
    private readonly Action<LocationPlace, PlaceOrigin, DateTimeOffset?>? _persist;
    private readonly Func<DateTimeOffset> _clock;

    private LocationPlace? _current;
    private PlaceOrigin _origin;
    private DateTimeOffset? _resolvedAt;

    /// <summary>用配置中已有的城市初始化服务。</summary>
    /// <param name="initialPlace">上次确定的位置；未确定过时为 <see langword="null"/>。</param>
    /// <param name="initialOrigin">上次的确定来源。</param>
    /// <param name="initialResolvedAt">上次的确定时刻。</param>
    /// <param name="persist">城市变化时写回配置的回调；为 <see langword="null"/> 时只在内存中保存。</param>
    /// <param name="clock">取当前时间的委托，便于测试有效期。</param>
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

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
    public event EventHandler? Changed;

    /// <inheritdoc />
    public void ApplyManual(LocationPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        Apply(place, PlaceOrigin.Manual);
    }

    /// <inheritdoc />
    public void ApplyAutoLocation(LocationPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        Apply(place, PlaceOrigin.Auto);
    }

    /// <inheritdoc />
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

        // 城市本身没有变化，不通知订阅方；只需要让写盘侧的确定时刻跟着失效。
        if (place is not null)
        {
            _persist?.Invoke(place, PlaceOrigin.Auto, null);
        }
    }

    /// <summary>写入位置并通知订阅方。</summary>
    /// <param name="place">要写入的位置。</param>
    /// <param name="origin">确定来源。</param>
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

    /// <summary>判断当前城市是否已超出自动定位的有效期。</summary>
    /// <returns>来源为自动定位且确定时刻落在有效期之外时为 <see langword="true"/>。</returns>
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
