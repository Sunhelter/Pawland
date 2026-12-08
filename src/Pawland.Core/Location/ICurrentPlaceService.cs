namespace Pawland.Core.Location;

/// <summary>
/// 当前城市的唯一真源（ADR-0007）：自动定位与手动检索只负责确定城市，结果都写入这里；
/// 天气胶囊、自动定位的方向判定与设置页展示都从这里读取，不再各自维护一份。
/// </summary>
/// <remarks>
/// <para><see cref="Changed"/> 可能在后台线程触发，订阅方需自行切回界面线程。</para>
/// <para>只有 <see cref="PlaceOrigin.Auto"/> 确定的城市会随时间失效，手动选择的城市不会过期。</para>
/// </remarks>
public interface ICurrentPlaceService
{
    /// <summary>当前城市；尚未确定时为 <see langword="null"/>。</summary>
    LocationPlace? Current { get; }

    /// <summary>当前城市的确定来源。</summary>
    PlaceOrigin Origin { get; }

    /// <summary>当前城市的确定时刻；尚未确定时为 <see langword="null"/>。</summary>
    DateTimeOffset? ResolvedAt { get; }

    /// <summary>当前城市是否已超过自动定位的有效期。</summary>
    /// <returns>来源为 <see cref="PlaceOrigin.Auto"/> 且确定时刻超出有效期时为 <see langword="true"/>；其余情况为 <see langword="false"/>。</returns>
    bool IsStale { get; }

    /// <summary>当前城市发生变化时触发，回到界面线程由订阅方自行调度。</summary>
    event EventHandler? Changed;

    /// <summary>写入用户手动选择的城市，来源记为 <see cref="PlaceOrigin.Manual"/>。</summary>
    /// <param name="place">用户选定的位置。</param>
    /// <exception cref="ArgumentNullException"><paramref name="place"/> 为 <see langword="null"/>。</exception>
    void ApplyManual(LocationPlace place);

    /// <summary>写入自动定位探测到的城市，来源记为 <see cref="PlaceOrigin.Auto"/>。</summary>
    /// <param name="place">探测到的位置。</param>
    /// <exception cref="ArgumentNullException"><paramref name="place"/> 为 <see langword="null"/>。</exception>
    void ApplyAutoLocation(LocationPlace place);

    /// <summary>
    /// 只在来源为自动定位时清掉确定时刻，使下一次探测重新执行；城市本身保留，
    /// 作为重新探测的方向依据与失败期间的展示回退。
    /// </summary>
    void InvalidateAutoLocation();
}
