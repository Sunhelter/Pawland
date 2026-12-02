using System.Text.Json;
using System.Text.Json.Serialization;
using Pawland.Core.Weather;

namespace Pawland.Core.Capsules;

/// <summary>
/// 胶囊快照与和风 quota 计数的源生成序列化上下文（ADR-0007）。
/// 用源生成的原因与配置一致：启动期不做反射，后续裁剪或 AOT 发布时读写不会失效。
/// </summary>
/// <remarks>
/// 缓存文件的选项刻意比配置文件更严格：允许注释与尾随逗号是为了容纳手工排查时留下的痕迹，
/// 枚举一律写成字符串，方便直接看懂缓存内容。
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
public sealed partial class CapsulesJsonContext : JsonSerializerContext
{
}
