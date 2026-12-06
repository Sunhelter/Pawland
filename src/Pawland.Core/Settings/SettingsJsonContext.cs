using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pawland.Core.Settings;

/// <summary>
/// 配置序列化的源生成上下文。用源生成而不是反射，既是启动期开销更小，
/// 也让后续启用裁剪或 AOT 发布时配置读写不会失效（ADR-0005）。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    // 反序列化时忽略大小写，避免手工修改配置文件大小写不一致时丢失字段。
    PropertyNameCaseInsensitive = true,
    // 枚举以字符串形式序列化（如小猫形态），便于人工阅读与调整配置文件。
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
