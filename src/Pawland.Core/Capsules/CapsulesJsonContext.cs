using System.Text.Json;
using System.Text.Json.Serialization;
using Pawland.Core.Weather;

namespace Pawland.Core.Capsules;

/// <summary>
/// 胶囊快照、自动定位缓存、区划目录、位置转换缓存与和风天气月度配额计数的源生成序列化上下文（ADR-0007）。
/// 使用源生成而非反射以降低启动期开销，并确保裁剪或 AOT 发布时读写稳定可靠。
/// </summary>
/// <remarks>
/// 缓存文件配置与配置文件一致地启用注释跳过与尾随逗号容忍，以兼容人工排查场景；
/// 枚举以字符串形式序列化，便于直接阅读缓存内容。
/// </remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(WeatherSnapshot))]
[JsonSerializable(typeof(AiQuotaSnapshot))]
[JsonSerializable(typeof(AiQuotaCacheState))]
[JsonSerializable(typeof(MonthlyQuotaState))]
[JsonSerializable(typeof(AutoLocationCacheState))]
[JsonSerializable(typeof(RegionCatalogCacheState))]
[JsonSerializable(typeof(WeatherLocationMapState))]
public sealed partial class CapsulesJsonContext : JsonSerializerContext
{
}
