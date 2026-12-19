using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 桥接协议常量与来源映射
/// </summary>
public static class QuotaBridgeProtocol
{
    public const string AppId = "pawland";

    public const int Version = 3;

    public const string TokenHeaderName = "X-Pawland-Token";

    public const string DefaultAccountId = QuotaEntryKey.DefaultAccountId;

    public const int DefaultPollIntervalSeconds = 60;

    public const string PollSecondsHeaderName = "X-Pawland-Poll-Seconds";

    public const string ScriptVersionHeaderName = "X-Pawland-Script-Version";

    public const string ClientKindHeaderName = "X-Pawland-Client-Kind";

    public const string ClientKindExtension = "extension";

    public const string ClientKindUserscript = "userscript";

    public const int MinPollIntervalSeconds = 15;

    public const int MaxPollIntervalSeconds = 600;

    /// <summary>
    /// 规范化桥接客户端类型标识
    /// </summary>
    public static string? NormalizeClientKind(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string value = raw.Trim();
        if (string.Equals(value, ClientKindExtension, StringComparison.OrdinalIgnoreCase))
        {
            return ClientKindExtension;
        }

        if (string.Equals(value, ClientKindUserscript, StringComparison.OrdinalIgnoreCase))
        {
            return ClientKindUserscript;
        }

        return null;
    }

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

/// <summary>
/// 桥接运行态快照
/// </summary>
public sealed record QuotaBridgeRuntimeState(
    DateTimeOffset? LastSyncAt,
    string? LastScriptVersion,
    AiQuotaProviderKind? LastSyncedProvider,
    DateTimeOffset? LastPlanCheckAt = null,
    int? ScriptPollIntervalSeconds = null,
    string? ClientKind = null)
{
    public static QuotaBridgeRuntimeState Empty { get; } = new(null, null, null);

    public bool HasSynced => LastSyncAt is not null;

    public bool HasPlanCheck => LastPlanCheckAt is not null;
}

/// <summary>
/// 桥接快照摄入事件参数
/// </summary>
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

/// <summary>
/// 桥接健康检查响应
/// </summary>
public sealed class QuotaBridgeHealthResponse
{
    public string App { get; set; } = QuotaBridgeProtocol.AppId;

    public int Protocol { get; set; } = QuotaBridgeProtocol.Version;

    public bool Paired { get; set; }
}

/// <summary>
/// 配对码交换请求
/// </summary>
public sealed class QuotaBridgePairRequest
{
    public string Code { get; set; } = string.Empty;

    public string? ScriptVersion { get; set; }
}

/// <summary>
/// 配对成功响应
/// </summary>
public sealed class QuotaBridgePairResponse
{
    public string Token { get; set; } = string.Empty;

    public int Port { get; set; }

    public string AppVersion { get; set; } = string.Empty;
}

/// <summary>
/// 客户端按需刷新计划响应
/// </summary>
public sealed class QuotaBridgePlanResponse
{
    public int Protocol { get; set; } = QuotaBridgeProtocol.Version;

    public int PollIntervalSeconds { get; set; } = QuotaBridgeProtocol.DefaultPollIntervalSeconds;

    public DateTimeOffset ServerTime { get; set; }

    public List<QuotaBridgePlanTask> Tasks { get; set; } = [];
}

/// <summary>
/// 刷新计划来源任务
/// </summary>
public sealed class QuotaBridgePlanTask
{
    public string AccountId { get; set; } = QuotaBridgeProtocol.DefaultAccountId;

    public string Provider { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AccountHint { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AuthUser { get; set; }

    public int RefreshIntervalSeconds { get; set; }

    public DateTimeOffset? LastSyncAt { get; set; }

    public DateTimeOffset NextRefreshAt { get; set; }

    public bool Due { get; set; }

    // 为 false 时省略该字段，客户端据此区分本轮手动排队的来源。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Manual { get; set; }
}

/// <summary>
/// 快照摄入请求
/// </summary>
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

    public string? PrepayBody { get; set; }

    public string? FreePackagesBody { get; set; }

    public string? PaidPackagesBody { get; set; }

    public string? AccountHint { get; set; }

    public string? ScriptVersion { get; set; }

    public DateTimeOffset? FetchedAt { get; set; }

    [JsonPropertyName("diag")]
    public string? DiagnosticMeta { get; init; }
}

/// <summary>
/// 快照摄入响应
/// </summary>
public sealed class QuotaBridgeIngestResponse
{
    public bool Accepted { get; set; }

    public string AccountId { get; set; } = QuotaBridgeProtocol.DefaultAccountId;

    public string Provider { get; set; } = string.Empty;

    public bool Succeeded { get; set; }

    public string Message { get; set; } = string.Empty;
}

/// <summary>
/// 桥接通用错误响应
/// </summary>
public sealed class QuotaBridgeErrorResponse
{
    public string Error { get; set; } = string.Empty;
}

/// <summary>
/// 客户端设置页账号清单响应
/// </summary>
public sealed class QuotaBridgeAccountsResponse
{
    public int Protocol { get; set; } = QuotaBridgeProtocol.Version;

    public DateTimeOffset ServerTime { get; set; }

    public int UpdateIntervalMinutes { get; set; }

    public List<QuotaBridgeAccountItem> Accounts { get; set; } = [];
}

/// <summary>
/// 账号清单网页源条目
/// </summary>
public sealed class QuotaBridgeAccountItem
{
    public string AccountId { get; set; } = QuotaBridgeProtocol.DefaultAccountId;

    public string Provider { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Family { get; set; }

    public string Label { get; set; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AccountHint { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AuthUser { get; set; }

    [JsonPropertyName("avatarUrl")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AvatarUrl { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlanName { get; init; }

    public bool Enabled { get; set; }

    public DateTimeOffset? LastSyncAt { get; set; }

    public bool? Succeeded { get; set; }

    public string Summary { get; set; } = string.Empty;

    public string ErrorMessage { get; set; } = string.Empty;
}

/// <summary>
/// 浏览器账号清单同步请求
/// </summary>
public sealed class QuotaBridgeSyncAccountsRequest
{
    public List<QuotaBridgeSyncAccountItem> Accounts { get; set; } = [];
}

/// <summary>
/// 浏览器同步账号提交项
/// </summary>
public sealed class QuotaBridgeSyncAccountItem
{
    public string AccountId { get; set; } = string.Empty;

    public string Family { get; set; } = string.Empty;

    public string Label { get; set; } = string.Empty;

    public string? AccountHint { get; set; }

    public int? AuthUser { get; set; }

    [JsonPropertyName("avatarUrl")]
    public string? AvatarUrl { get; set; }

    public List<QuotaBridgeSyncProviderItem> Providers { get; set; } = [];
}

/// <summary>
/// 浏览器同步账号来源开关项
/// </summary>
public sealed class QuotaBridgeSyncProviderItem
{
    public string Provider { get; set; } = string.Empty;

    public bool Enabled { get; set; }
}

/// <summary>
/// 浏览器账号清单同步响应
/// </summary>
public sealed class QuotaBridgeSyncAccountsResponse
{
    public bool Accepted { get; set; }

    public int AccountCount { get; set; }

    public int EntryCount { get; set; }
}

/// <summary>
/// 桥接协议序列化上下文
/// </summary>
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
[JsonSerializable(typeof(QuotaBridgeSyncAccountsRequest))]
[JsonSerializable(typeof(QuotaBridgeSyncAccountItem))]
[JsonSerializable(typeof(QuotaBridgeSyncProviderItem))]
[JsonSerializable(typeof(QuotaBridgeSyncAccountsResponse))]
[JsonSerializable(typeof(QuotaBridgeErrorResponse))]
public sealed partial class BridgeJsonContext : JsonSerializerContext
{
}
