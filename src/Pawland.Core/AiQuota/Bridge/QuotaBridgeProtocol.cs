using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>桥接协议常量、来源名映射、运行态与数据契约（ADR-0008），来源名固定取 <see cref="AiQuotaProviderKind"/> 的枚举名。</summary>
public static class QuotaBridgeProtocol
{
    public const string AppId = "pawland";

    public const int Version = 1;

    public const string TokenHeaderName = "X-Pawland-Token";

    // 单账号阶段的账号标识，为多账号扩展预留。
    public const string DefaultAccountId = "default";

    public const int DefaultPollIntervalSeconds = 60;

    public const string PollSecondsHeaderName = "X-Pawland-Poll-Seconds";

    public const int MinPollIntervalSeconds = 15;

    public const int MaxPollIntervalSeconds = 600;

    // 越界但合法的整数按边界裁剪；空值或非正整数返回 false，调用方保留上一次有效值。
    public static bool TryParsePollIntervalSeconds(string? raw, out int seconds)
    {
        seconds = 0;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        if (!int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) || value <= 0)
        {
            return false;
        }

        seconds = Math.Clamp(value, MinPollIntervalSeconds, MaxPollIntervalSeconds);
        return true;
    }

    // 只接受枚举名，拒绝 "3" 这类数字序号写法。
    public static bool TryParseProvider(string? name, out AiQuotaProviderKind kind)
    {
        kind = default;

        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        string value = name.Trim();

        foreach (AiQuotaProviderKind candidate in Enum.GetValues<AiQuotaProviderKind>())
        {
            if (string.Equals(value, candidate.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                kind = candidate;
                return true;
            }
        }

        return false;
    }

    public static string ProviderName(AiQuotaProviderKind kind) => kind.ToString();

    public static string DisplayName(AiQuotaProviderKind kind) => AiQuotaSettingsText.ProviderName(kind);
}

/// <summary>桥接服务的运行态快照（ADR-0008），计划检查时刻与轮询间隔仅存内存，重建即清空。</summary>
public sealed record QuotaBridgeRuntimeState(
    DateTimeOffset? LastSyncAt,
    string? LastScriptVersion,
    AiQuotaProviderKind? LastSyncedProvider,
    DateTimeOffset? LastPlanCheckAt = null,
    int? ScriptPollIntervalSeconds = null)
{
    public static QuotaBridgeRuntimeState Empty { get; } = new(null, null, null);

    public bool HasSynced => LastSyncAt is not null;

    public bool HasPlanCheck => LastPlanCheckAt is not null;
}

/// <summary>桥接服务摄入快照后的事件参数。</summary>
public sealed class QuotaBridgeSnapshotEventArgs : EventArgs
{
    public QuotaBridgeSnapshotEventArgs(AiQuotaSnapshot snapshot, QuotaBridgeRuntimeState state)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(state);

        Snapshot = snapshot;
        State = state;
    }

    public AiQuotaSnapshot Snapshot { get; }

    public QuotaBridgeRuntimeState State { get; }
}

/// <summary>健康检查响应，不透露令牌本身。</summary>
public sealed class QuotaBridgeHealthResponse
{
    public string App { get; set; } = QuotaBridgeProtocol.AppId;

    public int Protocol { get; set; } = QuotaBridgeProtocol.Version;

    public bool Paired { get; set; }
}

/// <summary>脚本提交一次性配对码的请求。</summary>
public sealed class QuotaBridgePairRequest
{
    public string Code { get; set; } = string.Empty;

    public string? ScriptVersion { get; set; }
}

/// <summary>配对成功后的响应：持久令牌、桥接端口与应用版本。</summary>
public sealed class QuotaBridgePairResponse
{
    public string Token { get; set; } = string.Empty;

    public int Port { get; set; }

    public string AppVersion { get; set; } = string.Empty;
}

/// <summary>脚本轮询的按需刷新计划（ADR-0008），只给「刷谁、何时刷」，不含凭据与额度数据。</summary>
public sealed class QuotaBridgePlanResponse
{
    public int Protocol { get; set; } = QuotaBridgeProtocol.Version;

    public int PollIntervalSeconds { get; set; } = QuotaBridgeProtocol.DefaultPollIntervalSeconds;

    public DateTimeOffset ServerTime { get; set; }

    public List<QuotaBridgePlanTask> Tasks { get; set; } = [];
}

/// <summary>刷新计划里的单个来源任务。</summary>
public sealed class QuotaBridgePlanTask
{
    public string AccountId { get; set; } = QuotaBridgeProtocol.DefaultAccountId;

    public string Provider { get; set; } = string.Empty;

    public int RefreshIntervalSeconds { get; set; }

    public DateTimeOffset? LastSyncAt { get; set; }

    public DateTimeOffset NextRefreshAt { get; set; }

    public bool Due { get; set; }

    // 为 false 时省略该字段，脚本据此区分本轮手动排队的来源。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Manual { get; set; }
}

/// <summary>脚本推送一次额度快照的请求，只搬运原始响应正文与状态码。</summary>
public sealed class QuotaBridgeIngestRequest
{
    public string? AccountId { get; set; }

    public string Provider { get; set; } = string.Empty;

    public int? StatusCode { get; set; }

    // 单接口来源（Gemini / Antigravity / Stitch / WorkBuddy）的原始响应正文。
    public string? Body { get; set; }

    public string? SummaryBody { get; set; }

    public string? AmountBody { get; set; }

    public string? CostBody { get; set; }

    public string? AccountHint { get; set; }

    public string? ScriptVersion { get; set; }

    public DateTimeOffset? FetchedAt { get; set; }
}

/// <summary>摄入结果响应。</summary>
public sealed class QuotaBridgeIngestResponse
{
    public bool Accepted { get; set; }

    public string Provider { get; set; } = string.Empty;

    public bool Succeeded { get; set; }

    public string Message { get; set; } = string.Empty;
}

/// <summary>通用错误响应，用于 400 / 401 / 404 / 405 / 413 等状态码。</summary>
public sealed class QuotaBridgeErrorResponse
{
    public string Error { get; set; } = string.Empty;
}

/// <summary>脚本设置页用的只读账号清单（ADR-0008），不含令牌、Cookie 或原始响应正文。</summary>
public sealed class QuotaBridgeAccountsResponse
{
    public int Protocol { get; set; } = QuotaBridgeProtocol.Version;

    public DateTimeOffset ServerTime { get; set; }

    public int UpdateIntervalMinutes { get; set; }

    public List<QuotaBridgeAccountItem> Accounts { get; set; } = [];
}

/// <summary>账号清单中的单个已接入网页源。</summary>
public sealed class QuotaBridgeAccountItem
{
    public string AccountId { get; set; } = QuotaBridgeProtocol.DefaultAccountId;

    public string Provider { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public bool Enabled { get; set; }

    public DateTimeOffset? LastSyncAt { get; set; }

    public bool? Succeeded { get; set; }

    public string Summary { get; set; } = string.Empty;

    public string ErrorMessage { get; set; } = string.Empty;
}

/// <summary>桥接协议的源生成序列化上下文（ADR-0008）：字段名统一 camelCase，不依赖运行期反射。</summary>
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
