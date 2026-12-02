using System.Text.Json;
using System.Text.Json.Serialization;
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

    /// <summary>会话保存时刻。</summary>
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
    /// <summary>读取一个槽位里的会话。</summary>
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
    /// <param name="payload">会话载荷。</param>
    /// <returns>确实写入时为 <see langword="true"/>。</returns>
    internal static bool Save(ISecretStore store, string slot, WebSessionPayload payload)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(payload);

        WebSessionPayload? existing = Load(store, slot);
        if (existing is not null
            && string.Equals(existing.CookieHeader, payload.CookieHeader, StringComparison.Ordinal)
            && string.Equals(existing.AccountLabel, payload.AccountLabel, StringComparison.Ordinal)
            && string.Equals(existing.Email, payload.Email, StringComparison.Ordinal)
            && string.Equals(existing.BaseUrl, payload.BaseUrl, StringComparison.Ordinal))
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
            return false;
        }
    }

    /// <summary>删除会话槽位，用于用户主动断开。</summary>
    /// <param name="store">凭据存储。</param>
    /// <param name="slot">槽位名。</param>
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
/// 网页会话的非敏感元信息查询，仅暴露保存时刻，绝不对外泄露 Cookie 或邮箱。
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
    {
        ArgumentNullException.ThrowIfNull(store);

        string? slot = provider switch
        {
            Capsules.AiQuotaProviderKind.GeminiWeb => SecretSlots.GeminiSession,
            Capsules.AiQuotaProviderKind.WorkBuddy => SecretSlots.WorkBuddySession,
            Capsules.AiQuotaProviderKind.AntigravityWeb => SecretSlots.AntigravityWebSession,
            _ => null,
        };

        if (slot is null)
        {
            return null;
        }

        WebSessionPayload? payload = AiQuotaSession.Load(store, slot);
        return payload is { SavedAt: DateTimeOffset savedAt } && savedAt != default
            ? savedAt
            : null;
    }
}
