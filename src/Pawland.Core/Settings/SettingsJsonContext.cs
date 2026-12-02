using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pawland.Core.Settings;

/// <summary>
/// 配置序列化的源生成上下文。用源生成而不是反射，既是启动期开销更小，
/// 也让后续启用裁剪或 AOT 发布时配置读写不会失效（ADR-0005）。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    // 手改时大小写写错也算同一字段，不静默当成未知字段丢掉。
    PropertyNameCaseInsensitive = true,
    // 枚举写成字符串（例如小猫形态），手改配置时不必记枚举序号。
    UseStringEnumConverter = true,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(PawlandSettings))]
[JsonSerializable(typeof(WeatherSettings))]
[JsonSerializable(typeof(AiQuotaSettings))]
[JsonSerializable(typeof(DiagnosticsSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext
{
}
