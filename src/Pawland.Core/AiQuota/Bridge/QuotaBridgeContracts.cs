namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 桥接协议的数据契约（ADR-0008）。字段与篡改猴脚本一一对应，统一 camelCase 序列化，
/// 用 <see cref="BridgeJsonContext"/> 的源生成元数据读写，不做反射。
/// </summary>
/// <remarks>
/// 这里只搬运「原始响应正文 + 状态码」，不含任何 Cookie 或会话令牌：
/// 凭据始终留在浏览器里，桥接服务只接收已解析前的只读接口内容。
/// </remarks>
public sealed class QuotaBridgeHealthResponse
{
    /// <summary>固定为 <see cref="QuotaBridgeProtocol.AppId"/>。</summary>
    public string App { get; set; } = QuotaBridgeProtocol.AppId;

    /// <summary>协议版本。</summary>
    public int Protocol { get; set; } = QuotaBridgeProtocol.Version;

    /// <summary>是否已经有持久配对令牌；不透露令牌本身。</summary>
    public bool Paired { get; set; }
}

/// <summary>脚本提交一次性配对码的请求。</summary>
public sealed class QuotaBridgePairRequest
{
    /// <summary>设置页生成的 128-bit 一次性配对码。</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>脚本版本，仅用于排障与状态展示。</summary>
    public string? ScriptVersion { get; set; }
}

/// <summary>配对成功后的响应：持久令牌、桥接端口与应用版本。</summary>
public sealed class QuotaBridgePairResponse
{
    /// <summary>256-bit Base64Url 持久令牌，脚本存进篡改猴存储并作为后续 <c>X-Pawland-Token</c> 发送。</summary>
    public string Token { get; set; } = string.Empty;

    /// <summary>桥接服务的实际监听端口。</summary>
    public int Port { get; set; }

    /// <summary>Pawland 应用版本，供脚本判断是否需要提示升级。</summary>
    public string AppVersion { get; set; } = string.Empty;
}

/// <summary>
/// 脚本轮询的服务端按需刷新计划（ADR-0008）：只给「刷谁、何时刷」，不含任何凭据与额度数据。
/// </summary>
public sealed class QuotaBridgePlanResponse
{
    /// <summary>协议版本。</summary>
    public int Protocol { get; set; } = QuotaBridgeProtocol.Version;

    /// <summary>建议的本地计划轮询间隔（秒）；脚本据此调整下一轮检查时间。</summary>
    public int PollIntervalSeconds { get; set; } = QuotaBridgeProtocol.DefaultPollIntervalSeconds;

    /// <summary>服务端当前时刻，脚本用它对齐本地时钟偏差。</summary>
    public DateTimeOffset ServerTime { get; set; }

    /// <summary>
    /// 本轮要刷的任务：至多一条常规任务，其后是宿主排队的手动任务；没有可刷来源时为空数组。
    /// 未启用的来源与 OpenCode Go 不会出现。
    /// </summary>
    /// <remarks>
    /// 常规任务按冷却期从队列里选一条；手动任务来自用户在设置页点「立即刷新」，
    /// 只追加在常规任务之后，且同一来源不会被同时派两次。
    /// </remarks>
    public List<QuotaBridgePlanTask> Tasks { get; set; } = [];
}

/// <summary>刷新计划里的单个来源任务。</summary>
public sealed class QuotaBridgePlanTask
{
    /// <summary>账号标识；单账号阶段为 <see cref="QuotaBridgeProtocol.DefaultAccountId"/>，为 Phase 4 多账号预留。</summary>
    public string AccountId { get; set; } = QuotaBridgeProtocol.DefaultAccountId;

    /// <summary>来源名，取 <see cref="Capsules.AiQuotaProviderKind"/> 的枚举名。</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>该来源的刷新间隔（秒），取自「模型用量」里的刷新间隔配置。</summary>
    public int RefreshIntervalSeconds { get; set; }

    /// <summary>最近一次同步时刻；从未同步过时为 <see langword="null"/>，序列化时省略该字段。</summary>
    public DateTimeOffset? LastSyncAt { get; set; }

    /// <summary>下一次到期时刻；从未同步过时等于 <see cref="QuotaBridgePlanResponse.ServerTime"/>。</summary>
    public DateTimeOffset NextRefreshAt { get; set; }

    /// <summary>下发给脚本的任务恒为应当立刻同步的那一条，因此这里固定为 <see langword="true"/>。</summary>
    public bool Due { get; set; }

    /// <summary>
    /// 是否由用户在设置页手动触发（「立即刷新」）：为 <see langword="true"/> 时代码追加在常规任务之后。
    /// 为 <see langword="false"/> 时不写该字段，脚本据此区分本轮手动排队的来源。
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Manual { get; set; }
}

/// <summary>脚本推送一次额度快照的请求。</summary>
public sealed class QuotaBridgeIngestRequest
{
    /// <summary>
    /// 账号标识；单账号阶段可省略，缺省按 <see cref="QuotaBridgeProtocol.DefaultAccountId"/> 处理，
    /// 为 Phase 4 多账号预留。回传给脚本的计划任务会带上同一个值。
    /// </summary>
    public string? AccountId { get; set; }

    /// <summary>来源名，取 <see cref="Capsules.AiQuotaProviderKind"/> 的枚举名。</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>接口的 HTTP 状态码，缺省按 200 处理。</summary>
    public int? StatusCode { get; set; }

    /// <summary>单接口来源（Gemini / Antigravity / WorkBuddy）的原始响应正文。</summary>
    public string? Body { get; set; }

    /// <summary>DeepSeek 账户概览接口的原始响应正文。</summary>
    public string? SummaryBody { get; set; }

    /// <summary>DeepSeek 用量接口的原始响应正文。</summary>
    public string? AmountBody { get; set; }

    /// <summary>DeepSeek 消费接口的原始响应正文。</summary>
    public string? CostBody { get; set; }

    /// <summary>可选账号提示（Gemini 用于脱敏展示登录邮箱）。</summary>
    public string? AccountHint { get; set; }

    /// <summary>脚本版本，仅用于排障与状态展示。</summary>
    public string? ScriptVersion { get; set; }

    /// <summary>采集时刻；缺省用服务端当前时间。</summary>
    public DateTimeOffset? FetchedAt { get; set; }
}

/// <summary>摄入结果响应。</summary>
public sealed class QuotaBridgeIngestResponse
{
    /// <summary>请求是否被协议层接受；<see langword="false"/> 时对应 HTTP 400。</summary>
    public bool Accepted { get; set; }

    /// <summary>来源名，请求里带的是什么就回什么，便于脚本核对。</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>本次解析出的快照是否成功。</summary>
    public bool Succeeded { get; set; }

    /// <summary>中文结果或失败原因，可直接展示在脚本菜单里。</summary>
    public string Message { get; set; } = string.Empty;
}

/// <summary>通用错误响应，用于 400 / 401 / 404 / 405 / 413 等状态码。</summary>
public sealed class QuotaBridgeErrorResponse
{
    /// <summary>中文错误说明，不含令牌、配对码或响应正文。</summary>
    public string Error { get; set; } = string.Empty;
}

/// <summary>
/// 脚本设置页用的只读账号清单（ADR-0008 演进）：当前已接入的网页源与各自最近一次同步摘要。
/// </summary>
/// <remarks>
/// 永不包含配对令牌、Cookie、原始响应正文或调用凭据：脚本只拿这份清单渲染卡片，
/// 真正的额度请求仍由它在浏览器里现场发起。
/// </remarks>
public sealed class QuotaBridgeAccountsResponse
{
    /// <summary>协议版本。</summary>
    public int Protocol { get; set; } = QuotaBridgeProtocol.Version;

    /// <summary>服务端当前时刻，脚本用它对齐本地时钟偏差。</summary>
    public DateTimeOffset ServerTime { get; set; }

    /// <summary>
    /// 常规任务的轮转间隔（分钟），取自「模型用量」里的更新间隔
    /// （<see cref="Settings.AiQuotaSettings.StaggeredPollIntervalMinutes"/>）。
    /// </summary>
    /// <remarks>
    /// 它描述的是后台轮转节奏（每隔这么久派发一条常规任务），不是「立即同步」的等待上限——
    /// 后者由脚本自己的轮询间隔（<see cref="QuotaBridgePlanResponse.PollIntervalSeconds"/>）决定。
    /// </remarks>
    public int UpdateIntervalMinutes { get; set; }

    /// <summary>已接入的网页源，按计划轮转顺序排列；未接入来源与 OpenCode Go 不会出现。</summary>
    public List<QuotaBridgeAccountItem> Accounts { get; set; } = [];
}

/// <summary>账号清单里的单个已接入网页源。</summary>
public sealed class QuotaBridgeAccountItem
{
    /// <summary>账号标识；单账号阶段固定为 <see cref="QuotaBridgeProtocol.DefaultAccountId"/>，为 Phase 4 多账号预留。</summary>
    public string AccountId { get; set; } = QuotaBridgeProtocol.DefaultAccountId;

    /// <summary>来源名，取 <see cref="Capsules.AiQuotaProviderKind"/> 的枚举名。</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>面向用户的来源名，与设置页、灵动岛同一套文案。</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>用户填的备注；Google 子产品读共享备注，没填过时为空串。</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>该来源是否参与更新；用户暂停（关掉开关）但没移除时为 <see langword="false"/>。</summary>
    public bool Enabled { get; set; }

    /// <summary>最近一次同步时刻，取胶囊里该来源快照的采集时刻；从未同步过时序列化时省略。</summary>
    public DateTimeOffset? LastSyncAt { get; set; }

    /// <summary>
    /// 最近一次同步是否成功；从未同步过时序列化时省略。
    /// </summary>
    /// <remarks>
    /// 失败后仍保留历史窗口时，胶囊里的快照会带着旧数据标过期（<c>IsStale</c>），
    /// 这里按「有失败原因就算失败」给 <see langword="false"/>，避免脚本设置页把失效账号显示成正常。
    /// </remarks>
    public bool? Succeeded { get; set; }

    /// <summary>额度摘要，与设置页标题下的那行同口径；没有快照时为空串。</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>失败或数据过期时的中文原因；正常时为空串。</summary>
    public string ErrorMessage { get; set; } = string.Empty;
}
