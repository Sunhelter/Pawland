using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Antigravity Web 额度源（ADR-0007 变更记录）。改为纯 HTTP：用户显式连接时从已登录的
/// <c>antigravity.google.com/remote</c> 只读取 Cookie 存进 DPAPI，之后用 <c>SAPISIDHASH</c>
/// 认证后台静默请求 <c>GetUserQuotaSummary</c>，不再需要浏览器常开，也不引入任何 CLI。
/// </summary>
/// <remarks>
/// <para>请求形式由 2026-12-02 与真实页面联调确认：<c>POST</c> 空 body，
/// <c>Content-Type: application/json+protobuf</c>，带 <c>x-goog-api-key</c>、
/// <c>x-user-agent: grpc-web-javascript/0.1</c>、<c>Origin: https://antigravity.google.com</c>
/// 与 <c>Authorization: SAPISIDHASH &lt;ts&gt;_&lt;sha1(ts + " " + SAPISID + " " + origin)&gt;</c>。
/// 实测只带 Cookie 或 Cookie + API Key 都是 401，补上该摘要才是 200；摘要按请求现算，
/// 因此不需要保存任何短期令牌。接口响应不含套餐名与账号，<c>PlanName</c> 与账号栏留空，不猜。</para>
/// <para>解析是静态纯函数，离线单测直接使用联调得到的脱敏样本。</para>
/// </remarks>
public sealed class AntigravityWebQuotaProvider : IAiQuotaProvider
{
    /// <summary>额度页面地址，取会话时的页面匹配依据。</summary>
    public const string RemotePageUrl = "https://antigravity.google.com/remote";

    public const string QuotaApiUrl =
        "https://aicode.clients6.google.com/$rpc/google.gca.aicode.v1alpha.JetskiRemoteAgentProxyService/GetUserQuotaSummary";

    /// <summary>站点源，参与 <c>SAPISIDHASH</c> 计算并作为 <c>Origin</c> 发送。</summary>
    public const string SiteOrigin = "https://antigravity.google.com";

    /// <summary>页面内置的公开 API Key（非用户凭据），接口要求随请求带上。</summary>
    public const string ApiKey = "AIzaSyCUicsvglkMf8CM2MPlGjopIcIxu3VJEDU";

    /// <summary>页面使用的 <c>x-user-agent</c>，接口按此识别调用方。</summary>
    public const string ApiUserAgent = "grpc-web-javascript/0.1";

    /// <summary>多账号下的身份索引，单账号为 0。</summary>
    public const int AuthUserIndex = 0;

    /// <summary>连接时读取 Cookie 的范围。</summary>
    private static readonly string[] CookieScopeUrls = ["https://antigravity.google.com/"];

    /// <summary>能证明会话已登录的 Cookie 名。</summary>
    private static readonly string[] SessionCookieNames = ["SID", "__Secure-1PSID", "__Secure-3PSID"];

    /// <summary>参与 <c>SAPISIDHASH</c> 计算的 Cookie 名，按优先级排列。</summary>
    private static readonly string[] SapisidCookieNames = ["SAPISID", "__Secure-3PAPISID", "__Secure-1PAPISID"];

    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;

    /// <summary>构造 Antigravity 额度源。</summary>
    /// <param name="secretStore">凭据存储，会话写入 <see cref="SecretSlots.AntigravityWebSession"/>。</param>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放；该客户端须关闭自动重定向。</param>
    public AntigravityWebQuotaProvider(ISecretStore secretStore, HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(secretStore);
        ArgumentNullException.ThrowIfNull(httpClient);

        _secretStore = secretStore;
        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.AntigravityWeb;

    /// <inheritdoc />
    public string DisplayName => "Antigravity";

    /// <summary>判断地址是否为 Antigravity 的 remote 页面（含会话子路径）。</summary>
    /// <returns>命中 <c>antigravity.google.com/remote</c> 及其子路径时为 <see langword="true"/>。</returns>
    public static bool IsRemotePage(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri
            || !string.Equals(uri.Host, "antigravity.google.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return uri.AbsolutePath.Equals("/remote", StringComparison.OrdinalIgnoreCase)
            || uri.AbsolutePath.StartsWith("/remote/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>判断 Cookie 域是否属于 Google 主域（额度接口挂在 <c>*.clients6.google.com</c>）。</summary>
    /// <param name="domain">Cookie 域，可带前导点。</param>
    /// <returns>属于 <c>google.com</c> 时为 <see langword="true"/>。</returns>
    public static bool IsAllowedCookieDomain(string? domain)
        => !string.IsNullOrWhiteSpace(domain)
            && string.Equals(domain.Trim().TrimStart('.'), "google.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>判断 Cookie 集合是否含登录态 Cookie。</summary>
    /// <param name="cookies">浏览器返回的 Cookie。</param>
    /// <returns>含 <c>SID</c> / <c>__Secure-1PSID</c> / <c>__Secure-3PSID</c> 之一时为 <see langword="true"/>。</returns>
    public static bool HasSessionCookie(IReadOnlyList<ChromiumCookie> cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);

        foreach (ChromiumCookie cookie in cookies)
        {
            if (cookie is null || string.IsNullOrWhiteSpace(cookie.Name))
            {
                continue;
            }

            foreach (string name in SessionCookieNames)
            {
                if (string.Equals(cookie.Name, name, StringComparison.Ordinal)
                    && !string.IsNullOrEmpty(cookie.Value))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>拼 <c>Cookie</c> 请求头，只保留 Google 主域下的条目。</summary>
    /// <param name="cookies">浏览器返回的 Cookie。</param>
    public static string BuildCookieHeader(IReadOnlyList<ChromiumCookie> cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);

        var builder = new StringBuilder(512);

        foreach (ChromiumCookie cookie in cookies)
        {
            if (cookie is null
                || string.IsNullOrWhiteSpace(cookie.Name)
                || !IsAllowedCookieDomain(cookie.Domain))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append("; ");
            }

            builder.Append(cookie.Name).Append('=').Append(cookie.Value);
        }

        return builder.ToString();
    }

    /// <summary>从 Cookie 头里取出参与摘要计算的 <c>SAPISID</c>。</summary>
    /// <param name="cookieHeader">已拼好的 Cookie 头。</param>
    /// <returns>Cookie 值；没有时为空串。</returns>
    public static string ExtractSapisid(string? cookieHeader)
    {
        if (string.IsNullOrWhiteSpace(cookieHeader))
        {
            return string.Empty;
        }

        foreach (string pair in cookieHeader.Split(
                     ';',
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separator = pair.IndexOf('=', StringComparison.Ordinal);
            if (separator <= 0)
            {
                continue;
            }

            string name = pair[..separator].Trim();
            foreach (string candidate in SapisidCookieNames)
            {
                if (string.Equals(name, candidate, StringComparison.Ordinal))
                {
                    string value = pair[(separator + 1)..].Trim();
                    if (value.Length > 0)
                    {
                        return value;
                    }
                }
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// 按站点约定拼 <c>Authorization</c> 头：<c>SAPISIDHASH &lt;ts&gt;_&lt;sha1&gt;</c>，
    /// 并同时给出 1P / 3P 的同值前缀（接口要求三个哈希都出现）。
    /// </summary>
    /// <param name="sapisid"><c>SAPISID</c> Cookie 值。</param>
    /// <param name="timestamp">Unix 秒级时间戳。</param>
    /// <returns><c>Authorization</c> 头；没有 Sapisid 时为空串。</returns>
    public static string BuildAuthorizationHeader(string? sapisid, long timestamp)
    {
        if (string.IsNullOrWhiteSpace(sapisid))
        {
            return string.Empty;
        }

        string digest = ComputeSapisidHash(sapisid, timestamp);
        string token = string.Concat(
            timestamp.ToString(CultureInfo.InvariantCulture),
            "_",
            digest);

        return string.Concat(
            "SAPISIDHASH ", token,
            " SAPISID1PHASH ", token,
            " SAPISID3PHASH ", token);
    }

    /// <returns>快照；结构不符或没有任何额度行时返回失败快照。</returns>
    public static AiQuotaSnapshot ParseQuotaSummary(string? json, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AntigravityWeb,
            DisplayName = "Antigravity",
            FetchedAt = fetchedAt,
        };

        if (string.IsNullOrWhiteSpace(json))
        {
            return Fail(snapshot, "Antigravity 额度接口没有返回内容，请稍后重试。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return Fail(snapshot, "Antigravity 额度接口返回的数据不是合法 JSON，接口结构可能已变更。");
        }

        using (document)
        {
            if (!TryFindGroups(document.RootElement, out JsonElement groups))
            {
                return Fail(snapshot, "Antigravity 额度接口返回的数据结构无法识别，接口结构可能已变更。");
            }

            var windows = new List<QuotaWindow>();

            foreach (JsonElement group in groups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Array || group.GetArrayLength() < 2)
                {
                    continue;
                }

                string groupName = group[1].ValueKind == JsonValueKind.String
                    ? group[1].GetString() ?? string.Empty
                    : string.Empty;

                if (group[0].ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                AppendWindows(group[0], groupName, windows, fetchedAt);
            }

            if (windows.Count == 0)
            {
                return Fail(snapshot, "Antigravity 额度接口没有返回可用的额度行。");
            }

            snapshot.Windows = windows;
            return snapshot;
        }
    }

    /// <inheritdoc />
    public async Task<AiQuotaSnapshot> FetchAsync(
        AiQuotaFetchContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        DateTimeOffset now = context.Now;

        try
        {
            WebSessionPayload? session = AiQuotaSession.Load(_secretStore, SecretSlots.AntigravityWebSession);
            if (session is not null)
            {
                (AiQuotaSnapshot snapshot, bool expired) = await FetchWithSessionAsync(session, now, cancellationToken)
                    .ConfigureAwait(false);

                // 会话失效时只有「添加账号」的一次性采集才允许再连浏览器取新 Cookie。
                if (!expired || !context.AllowInteractiveBrowserConnect)
                {
                    return snapshot;
                }
            }

            if (context.AllowInteractiveBrowserConnect)
            {
                AiQuotaSnapshot? captured = await CaptureSessionAsync(context, now, cancellationToken)
                    .ConfigureAwait(false);

                if (captured is not null)
                {
                    return captured;
                }
            }

            return Guidance(context, now);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Failure(now, DescribeFailure(ex));
        }
    }

    /// <inheritdoc />
    public void Disconnect() => AiQuotaSession.Clear(_secretStore, SecretSlots.AntigravityWebSession);

    /// <summary>用 DPAPI 会话请求额度接口。</summary>
    /// <returns>快照与「会话是否失效」标记；失效只上报状态，不删除凭据槽位。</returns>
    private async Task<(AiQuotaSnapshot Snapshot, bool Expired)> FetchWithSessionAsync(
        WebSessionPayload session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        string sapisid = ExtractSapisid(session.CookieHeader);
        if (sapisid.Length == 0)
        {
            return (Failure(now, $"Antigravity 会话缺少 SAPISID，{AiQuotaSession.ExpiredHint}"), true);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, QuotaApiUrl);
        request.Content = new ByteArrayContent([]);
        request.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json+protobuf");
        request.Headers.TryAddWithoutValidation("Cookie", session.CookieHeader);
        request.Headers.TryAddWithoutValidation("Origin", SiteOrigin);
        request.Headers.TryAddWithoutValidation("X-Goog-Api-Key", ApiKey);
        request.Headers.TryAddWithoutValidation(
            "X-Goog-AuthUser",
            AuthUserIndex.ToString(CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation("X-User-Agent", ApiUserAgent);
        request.Headers.TryAddWithoutValidation(
            "Authorization",
            BuildAuthorizationHeader(sapisid, now.ToUnixTimeSeconds()));

        // 与 WorkBuddy、Gemini 同口径：缺 UA 的裸请求容易被判成非浏览器流量。
        if (!string.IsNullOrWhiteSpace(session.UserAgent))
        {
            request.Headers.TryAddWithoutValidation("User-Agent", session.UserAgent);
        }

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return (Failure(now, "访问 Antigravity 额度接口失败，请检查网络后重试。"), false);
        }

        using (response)
        {
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return (
                    Failure(
                        now,
                        $"Antigravity 网页会话已失效（HTTP {(int)response.StatusCode}），{AiQuotaSession.ExpiredHint}"),
                    true);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return (Failure(now, "Antigravity 额度接口返回 HTTP 429，请求过于频繁，请稍后重试。"), false);
            }

            if (IsRedirect(response.StatusCode))
            {
                // 带 Cookie 的请求不跟随重定向：目标不是额度接口就不再发第二跳。
                return (Failure(now, "Antigravity 额度接口返回了重定向，已中止请求以免凭据被带到别处。"), false);
            }

            if (!response.IsSuccessStatusCode)
            {
                return (Failure(now, $"Antigravity 额度接口返回 HTTP {(int)response.StatusCode}，请稍后重试。"), false);
            }

            return (ParseQuotaSummary(body, now), false);
        }
    }

    /// <summary>显式连接路径：连一次浏览器取 Cookie 存进 DPAPI，然后立刻请求一次额度。</summary>
    /// <returns>采集结果；没有可用页面或读不到登录 Cookie 时为 <see langword="null"/>。</returns>
    private async Task<AiQuotaSnapshot?> CaptureSessionAsync(
        AiQuotaFetchContext context,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        IChromiumCdpClient? client = await context.GetCdpAsync(cancellationToken).ConfigureAwait(false);
        if (client is null)
        {
            return null;
        }

        IReadOnlyList<ChromiumTargetInfo> targets = await client
            .GetTargetsAsync(cancellationToken)
            .ConfigureAwait(false);

        ChromiumTargetInfo? target = CdpPageFinder.FindPage(targets, IsRemotePage);
        if (target is null)
        {
            return null;
        }

        IChromiumCdpSession session = await client
            .AttachToTargetAsync(target.TargetId, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            IReadOnlyList<ChromiumCookie> cookies = await client
                .GetCookiesAsync(session, CookieScopeUrls, cancellationToken)
                .ConfigureAwait(false);

            string cookieHeader = BuildCookieHeader(cookies);
            if (cookieHeader.Length == 0
                || !HasSessionCookie(cookies)
                || ExtractSapisid(cookieHeader).Length == 0)
            {
                return Failure(
                    now,
                    $"没有从 Antigravity 页面读到登录 Cookie。请确认浏览器中已登录 {RemotePageUrl} 后重试。");
            }

            string userAgent = await ReadUserAgentAsync(client, session, cancellationToken).ConfigureAwait(false);

            var payload = new WebSessionPayload
            {
                CookieHeader = cookieHeader,
                BaseUrl = RemotePageUrl,
                UserAgent = userAgent,
                SavedAt = now,
            };

            AiQuotaSession.Save(_secretStore, SecretSlots.AntigravityWebSession, payload);

            (AiQuotaSnapshot snapshot, bool expired) = await FetchWithSessionAsync(payload, now, cancellationToken)
                .ConfigureAwait(false);

            return expired
                ? Failure(now, "刚读取的 Antigravity 会话无法访问额度接口，请确认该账号已开通额度后重试。")
                : snapshot;
        }
        finally
        {
            await CdpSessionCleanup.DetachQuietlyAsync(client, session).ConfigureAwait(false);
        }
    }

    /// <summary>读取页面 <c>navigator.userAgent</c> 的只读脚本。</summary>
    private const string UserAgentScript = "navigator.userAgent";

    /// <param name="client">CDP 客户端。</param>
    /// <param name="session">已附加的页面会话。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面的 <c>navigator.userAgent</c>；读不到时为空串。</returns>
    private static async Task<string> ReadUserAgentAsync(
        IChromiumCdpClient client,
        IChromiumCdpSession session,
        CancellationToken cancellationToken)
    {
        ChromiumEvaluationResult evaluation = await client
            .EvaluateAsync(session, UserAgentScript, cancellationToken)
            .ConfigureAwait(false);

        if (!evaluation.Succeeded || string.IsNullOrWhiteSpace(evaluation.ValueJson))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(evaluation.ValueJson);
            return document.RootElement.ValueKind == JsonValueKind.String
                ? (document.RootElement.GetString() ?? string.Empty).Trim()
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    /// <summary>把一组的额度行转成窗口。</summary>
    private static void AppendWindows(
        JsonElement entries,
        string groupName,
        List<QuotaWindow> windows,
        DateTimeOffset fetchedAt)
    {
        foreach (JsonElement entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 4)
            {
                continue;
            }

            string label = entry[1].ValueKind == JsonValueKind.String
                ? entry[1].GetString() ?? string.Empty
                : string.Empty;

            // 第 4 项是剩余比例（0–1）：0.914 → 剩 91.4%。缺值时跳过，不补 0。
            if (label.Length == 0
                || entry[3].ValueKind != JsonValueKind.Number
                || !entry[3].TryGetDouble(out double ratio)
                || !double.IsFinite(ratio))
            {
                continue;
            }

            var window = new QuotaWindow
            {
                Group = groupName.Length > 0 ? groupName : null,
                Label = label,
                RemainingPercent = Math.Clamp(ratio, 0.0, 1.0) * 100.0,
            };

            // 第 6 项是重置时刻（Unix 秒字符串数组），第 7 项是说明文案；缺重置信息时留空。
            if (entry.GetArrayLength() >= 6
                && entry[5].ValueKind == JsonValueKind.Array
                && TryReadEpoch(entry[5], out DateTimeOffset resetsAt))
            {
                window.ResetsAt = resetsAt;
                window.ResetPrecision = ResetTimePrecision.Second;

                TimeSpan countdown = resetsAt - fetchedAt;
                window.ResetCountdown = countdown > TimeSpan.Zero
                    ? AiQuotaText.AlignDown(countdown, ResetTimePrecision.Second)
                    : null;
            }

            windows.Add(window);
        }
    }

    /// <summary>读取 Unix 秒时刻（数组首项，字符串或数字）。</summary>
    /// <param name="container">包含时刻的数组。</param>
    /// <param name="value">解析出的时刻。</param>
    /// <returns>解析成功时为 <see langword="true"/>。</returns>
    private static bool TryReadEpoch(JsonElement container, out DateTimeOffset value)
    {
        value = default;

        if (container.GetArrayLength() == 0)
        {
            return false;
        }

        JsonElement first = container[0];
        string? raw = first.ValueKind switch
        {
            JsonValueKind.String => first.GetString(),
            JsonValueKind.Number => first.GetRawText(),
            _ => null,
        };

        if (!long.TryParse(
                raw,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out long epoch)
            || epoch <= 0)
        {
            return false;
        }

        try
        {
            value = DateTimeOffset.FromUnixTimeSeconds(epoch);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }

    /// <summary>在响应里定位分组数组。</summary>
    /// <returns>找到时为 <see langword="true"/>。</returns>
    /// <remarks>联调得到的形态是 <c>[[[null, [groups...], "说明"]]]</c>：逐层取首项，兼容多包一层的情况。</remarks>
    private static bool TryFindGroups(JsonElement root, out JsonElement groups)
    {
        groups = default;
        JsonElement current = root;

        for (int depth = 0; depth < 4; depth++)
        {
            if (current.ValueKind != JsonValueKind.Array || current.GetArrayLength() == 0)
            {
                return false;
            }

            if (current.GetArrayLength() >= 2
                && current[0].ValueKind == JsonValueKind.Null
                && current[1].ValueKind == JsonValueKind.Array)
            {
                groups = current[1];
                return true;
            }

            current = current[0];
        }

        return false;
    }

    /// <summary>计算 <c>SAPISIDHASH</c> 的 SHA1 摘要（协议规定算法，不用于本项目的加密）。</summary>
    /// <param name="sapisid">SAPISID Cookie 值。</param>
    /// <param name="timestamp">Unix 秒级时间戳。</param>
    /// <returns>小写十六进制摘要。</returns>
    [SuppressMessage(
        "Security",
        "CA5350:Do not use weak cryptographic algorithms",
        Justification = "Google 的 SAPISIDHASH 请求摘要由站点协议规定为 SHA1，仅作请求校验，不承担本项目的数据保护职责。")]
    private static string ComputeSapisidHash(string sapisid, long timestamp)
    {
        string raw = $"{timestamp} {sapisid} {SiteOrigin}";
        byte[] digest = SHA1.HashData(Encoding.UTF8.GetBytes(raw));
        return Convert.ToHexStringLower(digest);
    }

    /// <summary>判断状态码是否需要手动跟随的重定向。</summary>
    /// <param name="statusCode">HTTP 状态码。</param>
    private static bool IsRedirect(HttpStatusCode statusCode) => statusCode
        is HttpStatusCode.MovedPermanently
        or HttpStatusCode.Redirect
        or HttpStatusCode.RedirectMethod
        or HttpStatusCode.TemporaryRedirect
        or HttpStatusCode.PermanentRedirect;

    /// <summary>采集页面没读到会话时的简短原因；页面缺失由「添加账号」弹窗自动打开。</summary>
    private static AiQuotaSnapshot Guidance(AiQuotaFetchContext context, DateTimeOffset now)
    {
        string prefix = context.Cdp is null && context.CdpUnavailableReason.Length > 0
            ? context.CdpUnavailableReason + " "
            : string.Empty;

        return Failure(now, prefix + "没有读到 Antigravity 页面会话，请确认浏览器里已登录该账号。");
    }

    /// <summary>构造失败快照。</summary>
    private static AiQuotaSnapshot Failure(DateTimeOffset now, string message) => Fail(
        new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AntigravityWeb,
            DisplayName = "Antigravity",
            FetchedAt = now,
        },
        message);

    /// <summary>把快照标记为失败。</summary>
    private static AiQuotaSnapshot Fail(AiQuotaSnapshot snapshot, string message)
    {
        snapshot.Succeeded = false;
        snapshot.ErrorMessage = message;
        snapshot.Windows = [];
        return snapshot;
    }

    /// <summary>把异常翻译成可直接展示的中文原因。</summary>
    private static string DescribeFailure(Exception exception) => exception switch
    {
        CdpProtocolException => "与浏览器的调试连接已中断，请确认浏览器仍在运行后重试。",
        TimeoutException => "读取 Antigravity 额度超时，请稍后重试。",
        HttpRequestException => "访问 Antigravity 额度接口失败，请检查网络后重试。",
        _ => "读取 Antigravity 额度时出现异常，请稍后重试。",
    };
}
