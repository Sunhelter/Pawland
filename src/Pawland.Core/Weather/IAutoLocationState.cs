namespace Pawland.Core.Weather;

/// <summary>
/// 自动定位服务的可读状态（ADR-0007）。上层据此展示当前使用的城市与最近一次定位结果，
/// 不再各自维护一套 IP 城市查询状态。
/// </summary>
public interface IAutoLocationState
{
    /// <summary>最近一次有效定位得到的城市；从未定位且无缓存时为 <see langword="null"/>。</summary>
    WeatherLocation? AutoLocation { get; }

    /// <summary>最近一次定位是否未能取得新的有效坐标（含改用了上次有效缓存的情形）。</summary>
    bool LastLocateFailed { get; }

    /// <summary>丢弃内存与磁盘中的定位缓存，使下一次定位重新发起查询。</summary>
    void Reset();
}
