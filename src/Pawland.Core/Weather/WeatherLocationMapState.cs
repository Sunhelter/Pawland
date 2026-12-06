namespace Pawland.Core.Weather;

/// <summary>
/// 第二层位置转换的持久化缓存内容（ADR-0007）。按区划代码与数据源成对保存，
/// 不同数据源的槽位相互隔离，只保存位置参数，不含任何凭据。
/// </summary>
public sealed class WeatherLocationMapState
{
    /// <summary>已转换的位置条目，按写入顺序排列。</summary>
    public List<WeatherLocationMapping> Mappings { get; set; } = [];
}
