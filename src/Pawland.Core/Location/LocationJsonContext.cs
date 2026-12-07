using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pawland.Core.Location;

/// <summary>
/// 自动定位缓存的源生成序列化上下文（ADR-0007）。使用源生成而非反射以降低启动期开销，
/// 并确保裁剪或 AOT 发布时读写稳定可靠。
/// </summary>
/// <remarks>缓存文件与配置文件一致地启用注释跳过与尾随逗号容忍，便于人工排查。</remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(LocationCacheState))]
public sealed partial class LocationJsonContext : JsonSerializerContext
{
}
