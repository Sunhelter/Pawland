using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 桥接协议与运行态的源生成序列化上下文（ADR-0008）。与配置、缓存一致：
/// 不依赖运行期反射，字段名统一 camelCase，读写都在桥接服务的请求线程里完成。
/// </summary>
/// <remarks>响应不写缩进：体积越小越好，也避免脚本里做多余处理。</remarks>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(QuotaBridgeHealthResponse))]
[JsonSerializable(typeof(QuotaBridgePairRequest))]
[JsonSerializable(typeof(QuotaBridgePairResponse))]
[JsonSerializable(typeof(QuotaBridgeIngestRequest))]
[JsonSerializable(typeof(QuotaBridgeIngestResponse))]
[JsonSerializable(typeof(QuotaBridgePlanResponse))]
[JsonSerializable(typeof(QuotaBridgePlanTask))]
[JsonSerializable(typeof(QuotaBridgeAccountsResponse))]
[JsonSerializable(typeof(QuotaBridgeAccountItem))]
[JsonSerializable(typeof(QuotaBridgeErrorResponse))]
public sealed partial class BridgeJsonContext : JsonSerializerContext
{
}
