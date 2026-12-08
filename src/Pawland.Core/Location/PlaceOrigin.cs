namespace Pawland.Core.Location;

/// <summary>
/// 当前城市的确定来源（ADR-0007）：自动定位与手动检索都是确定城市的手段，结果统一落到同一份当前城市上。
/// </summary>
public enum PlaceOrigin
{
    /// <summary>尚未确定任何城市。</summary>
    None,

    /// <summary>由自动定位探测确定，超过有效期后允许重新探测。</summary>
    Auto,

    /// <summary>由用户在设置中手动选择确定，不会因时间推移而失效。</summary>
    Manual,
}
