using System.Text.Json;
using System.Text.Json.Serialization;
using Pawland.Core.Diagnostics;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 网页会话凭据的载荷（ADR-0007）。只经 <see cref="ISecretStore"/> 加密落盘，
/// 绝不进入 <c>settings.json</c> 或快照缓存文件。
/// </summary>
internal sealed class WebSessionPayload
{
    /// <summary>拼好的 <c>Cookie</c> 请求头，已按目标站点域名过滤。</summary>
    public string CookieHeader { get; set; } = string.Empty;

    /// <summary>脱敏后的账号标识，例如 <c>zh***@gmail.com</c>；未知时为空串。</summary>
    public string AccountLabel { get; set; } = string.Empty;

    /// <summary>
    /// 站点登录邮箱（仅 Gemini 用它作为 GraphQL 的 <c>authuser</c> 参数）。
    /// 只在 DPAPI 密文里出现，界面上展示的是脱敏后的 <see cref="AccountLabel"/>。
    /// </summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>采集时页面的来源地址，便于失效后给出准确的重新登录入口。</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// 采集时页面的 <c>navigator.userAgent</c>。纯 HTTP 刷新用它复刻浏览器身份，
    /// 版本随用户浏览器走，不写死；为空时回退来源常量。
    /// </summary>
    public string UserAgent { get; set; } = string.Empty;

    public DateTimeOffset SavedAt { get; set; }
}

/// <summary>
/// 网页会话载荷的源生成序列化上下文。凭据只在内存与 DPAPI 密文之间流转，
/// 这里用源生成避免启动期反射，也便于后续裁剪发布。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(WebSessionPayload))]
internal sealed partial class AiQuotaJsonContext : JsonSerializerContext
{
}

/// <summary>网页会话的读写封装，统一处理「读不到 / 内容损坏」两种失败。</summary>
internal static class AiQuotaSession
{
    /// <summary>
    /// 会话失效后的统一引导。重新连接只发生在设置页的「添加账号」弹窗里（一次性 CDP 采集），
    /// 普通「刷新」已是纯 HTTP，不能再让用户以为刷新会重连浏览器。
    /// </summary>
    internal const string ExpiredHint = "请在设置页「模型用量」中重新连接该账号。";

    /// <param name="store">凭据存储。</param>
    /// <param name="slot">槽位名，取自 <see cref="SecretSlots"/>。</param>
    /// <returns>会话载荷；槽位不存在、密文解不开或内容不是合法 JSON 时为 <see langword="null"/>。</returns>
    internal static WebSessionPayload? Load(ISecretStore store, string slot)
    {
        ArgumentNullException.ThrowIfNull(store);

        string? text;
        try
        {
            text = store.ReadString(slot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        try
        {
            WebSessionPayload? payload = JsonSerializer.Deserialize(text, AiQuotaJsonContext.Default.WebSessionPayload);
            return string.IsNullOrWhiteSpace(payload?.CookieHeader) ? null : payload;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>保存会话；内容与已存内容完全一致时跳过写入，避免每次刷新都触碰 DPAPI。</summary>
    /// <param name="store">凭据存储。</param>
    /// <param name="slot">槽位名。</param>
    /// <param name="payload">要保存的会话载荷。</param>
    /// <param name="diagnostics">日志；写入失败时记一条 Error，便于区分「内容未变」与「写不进去」。</param>
    /// <returns>确实写入时为 <see langword="true"/>。</returns>
    internal static bool Save(
        ISecretStore store,
        string slot,
        WebSessionPayload payload,
        Log? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(payload);

        WebSessionPayload? existing = Load(store, slot);
        if (existing is not null
            && string.Equals(existing.CookieHeader, payload.CookieHeader, StringComparison.Ordinal)
            && string.Equals(existing.AccountLabel, payload.AccountLabel, StringComparison.Ordinal)
            && string.Equals(existing.Email, payload.Email, StringComparison.Ordinal)
            && string.Equals(existing.BaseUrl, payload.BaseUrl, StringComparison.Ordinal)
            && string.Equals(existing.UserAgent, payload.UserAgent, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            store.WriteString(slot, JsonSerializer.Serialize(payload, AiQuotaJsonContext.Default.WebSessionPayload));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 凭据写不进去只影响下次刷新能否静默进行，本次结果照常返回。
            diagnostics?.Write(DateTimeOffset.Now, LogLevel.Error, "quota/credential/save", ex);
            return false;
        }
    }

    /// <summary>删除会话槽位，用于用户主动断开。</summary>
    internal static void Clear(ISecretStore store, string slot)
    {
        ArgumentNullException.ThrowIfNull(store);

        try
        {
            store.Delete(slot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 删除失败不影响调用方流程。
        }
    }
}

/// <summary>
/// 某个来源的网页会话状态（ADR-0007）：是否已保存，以及保存时刻（仅结构化会话记录时刻）。
/// </summary>
/// <remarks>
/// <see cref="SavedAt"/> 为 <see langword="null"/> 不代表没有会话：DeepSeek 只保存一个访问令牌，
/// 载荷里没有时间戳，界面只展示「已连接」而不编造保存时刻。
/// </remarks>
/// <param name="HasSession">凭据槽位里是否有可用的会话。</param>
/// <param name="SavedAt">会话保存时刻；该来源不记录时刻时为 <see langword="null"/>。</param>
public readonly record struct AiQuotaSessionState(bool HasSession, DateTimeOffset? SavedAt);

/// <summary>
/// 网页会话的非敏感元信息查询，仅暴露是否存在与保存时刻，绝不对外泄露 Cookie、令牌或邮箱。
/// </summary>
public static class AiQuotaSessionMetadata
{
    /// <summary>
    /// 读取指定来源最近一次保存网页会话的时刻，用于在会话失效时记录存活时长。
    /// </summary>
    /// <param name="store">凭据存储。</param>
    /// <param name="provider">AI 额度来源。</param>
    /// <returns>会话保存时刻；该来源不使用结构化网页会话或尚未连接时为 <see langword="null"/>。</returns>
    public static DateTimeOffset? TryReadSavedAt(ISecretStore store, Capsules.AiQuotaProviderKind provider)
        => ReadState(store, provider).SavedAt;

    /// <summary>
    /// 读取指定来源的会话状态，供设置页展示「已保存时刻 / 已连接 / 未连接」并决定「断开会话」是否可用。
    /// </summary>
    /// <param name="store">凭据存储。</param>
    /// <param name="provider">AI 额度来源。</param>
    /// <returns>会话状态；该来源不用网页会话（例如 OpenCode Go 只存 API Key）时两项均为空。</returns>
    public static AiQuotaSessionState ReadState(ISecretStore store, Capsules.AiQuotaProviderKind provider)
    {
        ArgumentNullException.ThrowIfNull(store);

        string? slot = SessionSlotOf(provider);
        if (slot is null)
        {
            return default;
        }

        // DeepSeek 存的是裸访问令牌而非结构化载荷，读不出保存时刻，只回「有没有」。
        if (provider == Capsules.AiQuotaProviderKind.DeepSeekWeb)
        {
            return new AiQuotaSessionState(ReadTokenExists(store, slot), null);
        }

        WebSessionPayload? payload = AiQuotaSession.Load(store, slot);
        if (payload is null)
        {
            return default;
        }

        return new AiQuotaSessionState(
            HasSession: true,
            SavedAt: payload.SavedAt == default ? null : payload.SavedAt);
    }

    /// <summary>
    /// 清除指定来源的网页会话，用于设置页的「断开会话」入口。
    /// </summary>
    /// <param name="store">凭据存储。</param>
    /// <param name="provider">AI 额度来源。</param>
    /// <returns>该来源使用网页会话且槽位已删除时为 <see langword="true"/>。</returns>
    public static bool ClearSession(ISecretStore store, Capsules.AiQuotaProviderKind provider)
    {
        ArgumentNullException.ThrowIfNull(store);

        string? slot = SessionSlotOf(provider);
        if (slot is null)
        {
            return false;
        }

        try
        {
            return store.Delete(slot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// 判断某个来源当前是否还留有凭据（网页会话或 API Key），供设置页判断「已接入账号」是否还存在。
    /// </summary>
    /// <param name="store">凭据存储。</param>
    /// <param name="provider">AI 额度来源。</param>
    /// <returns>凭据槽位里有内容时为 <see langword="true"/>。</returns>
    public static bool HasCredential(ISecretStore store, Capsules.AiQuotaProviderKind provider)
    {
        ArgumentNullException.ThrowIfNull(store);

        // OpenCode Go 只存一个 API Key，没有会话载荷可读。
        if (provider == Capsules.AiQuotaProviderKind.OpenCodeGo)
        {
            return ReadTokenExists(store, SecretSlots.OpenCodeGoApiKey);
        }

        return ReadState(store, provider).HasSession;
    }

    /// <summary>取来源对应的网页会话槽位；不用网页会话的来源返回 <see langword="null"/>。</summary>
    /// <param name="provider">AI 额度来源。</param>
    private static string? SessionSlotOf(Capsules.AiQuotaProviderKind provider) => provider switch
    {
        Capsules.AiQuotaProviderKind.GeminiWeb => SecretSlots.GeminiSession,
        Capsules.AiQuotaProviderKind.WorkBuddy => SecretSlots.WorkBuddySession,
        Capsules.AiQuotaProviderKind.AntigravityWeb => SecretSlots.AntigravityWebSession,
        Capsules.AiQuotaProviderKind.DeepSeekWeb => SecretSlots.DeepSeekWebSession,
        _ => null,
    };

    /// <summary>判断纯令牌槽位里是否有内容，读取失败一律按没有处理。</summary>
    private static bool ReadTokenExists(ISecretStore store, string slot)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(store.ReadString(slot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }
}
