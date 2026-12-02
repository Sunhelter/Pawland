using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Gemini Web 额度源（ADR-0007）。优先从已打开的 <c>gemini.google.com/usage</c> 页面只读提取；
/// 拿不到页面时用 DPAPI 保存过的会话在后台拉取同一页面，仍然解析不出就给出明确的操作引导。
/// </summary>
/// <remarks>
/// <para>只读取 <c>.google.com</c> 与 <c>.gemini.google.com</c> 两个域下的 Cookie，其他域
/// （YouTube、Gmail 等）一律丢弃，避免把无关凭据写进凭据库。</para>
/// <para>页面解析与 Cookie 过滤都做成静态纯函数，可离线喂合成文本单测。</para>
/// </remarks>
public sealed class GeminiWebQuotaProvider : IAiQuotaProvider
{
    /// <summary>Gemini 用量页地址。</summary>
    public const string UsagePageUrl = "https://gemini.google.com/usage";

    /// <summary>Edge 的远程调试开关页面，出现在引导文案里。</summary>
    public const string RemoteDebuggingPage = "edge://inspect/#remote-debugging";

    /// <summary>读取页面文本与账号信息的只读脚本。</summary>
    public const string UsagePageScript =
        "(() => { const body = document.body ? document.body.innerText : '';"
        + " const mail = document.querySelector('a[href^=\"mailto:\"]');"
        + " return { text: body, email: mail ? mail.getAttribute('href') : '' }; })()";

    /// <summary>允许保存 Cookie 的域名（去掉前导点后比较）。</summary>
    private static readonly string[] AllowedCookieDomains = ["google.com", "gemini.google.com"];

    /// <summary>读取 Cookie 时限定的地址范围。</summary>
    private static readonly string[] CookieScopeUrls = ["https://gemini.google.com/"];

    /// <summary>页面文案到额度窗口标签的映射。</summary>
    private static readonly QuotaLabelRule[] LabelRules =
    [
        new("5 小时", "5 小时"),
        new("5小时", "5 小时"),
        new("five hour", "5 小时"),
        new("five-hour", "5 小时"),
        new("每周", "每周"),
        new("weekly", "每周"),
        new("每天", "每天"),
        new("daily", "每天"),
        new("每月", "每月"),
        new("monthly", "每月"),
    ];

    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;

    /// <summary>构造 Gemini 额度源。</summary>
    /// <param name="secretStore">凭据存储，会话写入 <see cref="SecretSlots.GeminiSession"/>。</param>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    public GeminiWebQuotaProvider(ISecretStore secretStore, HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(secretStore);
        ArgumentNullException.ThrowIfNull(httpClient);

        _secretStore = secretStore;
        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.GeminiWeb;

    /// <inheritdoc />
    public string DisplayName => "Gemini";

    /// <summary>判断地址是否为 Gemini 用量页（含 <c>/u/&lt;数字&gt;/usage</c> 多账号形态）。</summary>
    /// <param name="uri">页面地址。</param>
    /// <returns>命中时为 <see langword="true"/>。</returns>
    public static bool IsUsagePage(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri
            || !string.Equals(uri.Host, "gemini.google.com", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        return segments.Length switch
        {
            1 => string.Equals(segments[0], "usage", StringComparison.OrdinalIgnoreCase),
            3 => string.Equals(segments[0], "u", StringComparison.OrdinalIgnoreCase)
                && segments[1].Length > 0
                && segments[1].All(char.IsAsciiDigit)
                && string.Equals(segments[2], "usage", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    /// <summary>判断 Cookie 域是否属于允许保存的范围。</summary>
    /// <param name="domain">Cookie 域，可带前导点。</param>
    /// <returns>属于 <c>google.com</c> 或 <c>gemini.google.com</c> 时为 <see langword="true"/>。</returns>
    public static bool IsAllowedCookieDomain(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
        {
            return false;
        }

        string normalized = domain.Trim().TrimStart('.');

        foreach (string allowed in AllowedCookieDomains)
        {
            if (string.Equals(normalized, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>解析 Gemini 用量页文本。</summary>
    /// <param name="text">页面纯文本，可以为 <see langword="null"/>。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照；解析不出额度窗口时返回失败快照，不抛异常。</returns>
    public static AiQuotaSnapshot ParseUsageText(string? text, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            FetchedAt = fetchedAt,
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail(snapshot, "没有读取到 Gemini 用量页内容，请确认页面已打开并加载完成。");
        }

        List<QuotaWindow> windows = QuotaTextLines.Collect(text, LabelRules, groupSelector: null, fetchedAt);
        if (windows.Count == 0)
        {
            return Fail(
                snapshot,
                $"未能从 Gemini 用量页识别到额度信息，请确认页面已完整加载（{UsagePageUrl}）后重试。");
        }

        snapshot.PlanName = DetectPlan(text);
        snapshot.AccountLabel = AiQuotaText.MaskEmail(text);
        snapshot.Windows = windows;
        return snapshot;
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
            if (context.Cdp is IChromiumCdpClient client)
            {
                AiQuotaSnapshot? live = await FetchFromBrowserAsync(client, now, cancellationToken).ConfigureAwait(false);
                if (live is not null)
                {
                    return live;
                }
            }

            return await FetchFromStoredSessionAsync(context, now, cancellationToken).ConfigureAwait(false);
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
    public void Disconnect() => AiQuotaSession.Clear(_secretStore, SecretSlots.GeminiSession);

    /// <summary>从已打开的用量页读取额度，并顺手刷新保存的会话。</summary>
    /// <param name="client">CDP 客户端。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>采集结果；没有打开用量页时返回 <see langword="null"/>，交给会话回退路径处理。</returns>
    private async Task<AiQuotaSnapshot?> FetchFromBrowserAsync(
        IChromiumCdpClient client,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ChromiumTargetInfo> targets = await client
            .GetTargetsAsync(cancellationToken)
            .ConfigureAwait(false);

        ChromiumTargetInfo? target = CdpPageFinder.FindPage(targets, IsUsagePage);
        if (target is null)
        {
            return null;
        }

        IChromiumCdpSession session = await client
            .AttachToTargetAsync(target.TargetId, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            ChromiumEvaluationResult evaluation = await client
                .EvaluateAsync(session, UsagePageScript, cancellationToken)
                .ConfigureAwait(false);

            if (!evaluation.Succeeded)
            {
                return Failure(now, "Gemini 用量页脚本执行失败，请刷新页面后重试。");
            }

            (string text, string email) = ReadPagePayload(evaluation.ValueJson);
            AiQuotaSnapshot snapshot = ParseUsageText(text, now);

            string accountLabel = AiQuotaText.MaskEmail(email);
            if (accountLabel.Length > 0)
            {
                snapshot.AccountLabel = accountLabel;
            }

            IReadOnlyList<ChromiumCookie> cookies = await client
                .GetCookiesAsync(session, CookieScopeUrls, cancellationToken)
                .ConfigureAwait(false);

            string cookieHeader = BuildCookieHeader(cookies);
            if (cookieHeader.Length > 0)
            {
                AiQuotaSession.Save(_secretStore, SecretSlots.GeminiSession, new WebSessionPayload
                {
                    CookieHeader = cookieHeader,
                    AccountLabel = snapshot.AccountLabel,
                    BaseUrl = UsagePageUrl,
                    SavedAt = now,
                });
            }

            return snapshot;
        }
        finally
        {
            await CdpSessionCleanup.DetachQuietlyAsync(client, session).ConfigureAwait(false);
        }
    }

    /// <summary>用已保存的会话在后台拉取用量页，作为「页面没打开」时的降级路径。</summary>
    /// <param name="context">采集上下文。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    private async Task<AiQuotaSnapshot> FetchFromStoredSessionAsync(
        AiQuotaFetchContext context,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        WebSessionPayload? session = AiQuotaSession.Load(_secretStore, SecretSlots.GeminiSession);
        if (session is null)
        {
            return Guidance(context, now);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, UsagePageUrl);
        request.Headers.TryAddWithoutValidation("Cookie", session.CookieHeader);
        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return Failure(now, "访问 Gemini 用量页失败，请检查网络后重试。");
        }

        using (response)
        {
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return Failure(now, "Gemini 网页会话已失效，请在浏览器中重新打开用量页后再连接。");
            }

            Uri? finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is not null
                && !string.Equals(finalUri.Host, "gemini.google.com", StringComparison.OrdinalIgnoreCase))
            {
                return Failure(now, "Gemini 网页会话已失效（被重定向到登录页），请重新连接。");
            }

            if (!response.IsSuccessStatusCode)
            {
                return Failure(
                    now,
                    $"Gemini 用量页返回 HTTP {(int)response.StatusCode}，请稍后重试。");
            }

            string html = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            AiQuotaSnapshot snapshot = ParseUsageText(AiQuotaHtml.ToPlainText(html), now);

            if (!snapshot.Succeeded)
            {
                // 页面是前端渲染的，后台拿到的 HTML 通常没有额度数据，引导用户把页面打开。
                return Guidance(context, now);
            }

            if (session.AccountLabel.Length > 0)
            {
                snapshot.AccountLabel = session.AccountLabel;
            }

            return snapshot;
        }
    }

    /// <summary>生成「怎么让采集跑起来」的中文引导。</summary>
    /// <param name="context">采集上下文。</param>
    /// <param name="now">当前时刻。</param>
    private static AiQuotaSnapshot Guidance(AiQuotaFetchContext context, DateTimeOffset now)
    {
        string prefix = context.Cdp is null
            ? context.CdpUnavailableReason + (context.CdpUnavailableReason.Length > 0 ? " " : string.Empty)
            : "未找到已打开的 Gemini 用量页。";

        return Failure(
            now,
            $"{prefix}请在浏览器中打开 {UsagePageUrl}，并确认已在 {RemoteDebuggingPage} 开启远程调试后重试。");
    }

    /// <summary>拼 <c>Cookie</c> 请求头，只保留 Google 域下的条目。</summary>
    /// <param name="cookies">浏览器返回的 Cookie。</param>
    internal static string BuildCookieHeader(IReadOnlyList<ChromiumCookie> cookies)
    {
        ArgumentNullException.ThrowIfNull(cookies);

        var builder = new StringBuilder(256);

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

    /// <summary>从脚本返回值里读页面文本与账号邮箱。</summary>
    /// <param name="valueJson">脚本返回值的 JSON 文本。</param>
    private static (string Text, string Email) ReadPagePayload(string? valueJson)
    {
        if (string.IsNullOrWhiteSpace(valueJson))
        {
            return (string.Empty, string.Empty);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(valueJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (string.Empty, string.Empty);
            }

            string email = AiQuotaText.ReadString(root, "email");
            if (email.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                email = email["mailto:".Length..];
            }

            return (AiQuotaText.ReadString(root, "text"), email);
        }
        catch (JsonException)
        {
            return (string.Empty, string.Empty);
        }
    }

    /// <summary>从页面文本里识别套餐名。</summary>
    /// <param name="text">页面纯文本。</param>
    private static string DetectPlan(string text)
    {
        string[] plans = ["Google AI Ultra", "Google AI Pro", "Gemini Advanced"];

        foreach (string plan in plans)
        {
            if (text.Contains(plan, StringComparison.OrdinalIgnoreCase))
            {
                return plan;
            }
        }

        return string.Empty;
    }

    /// <summary>构造失败快照。</summary>
    /// <param name="now">快照时刻。</param>
    /// <param name="message">中文原因。</param>
    private static AiQuotaSnapshot Failure(DateTimeOffset now, string message) => Fail(
        new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            FetchedAt = now,
        },
        message);

    /// <summary>把快照标记为失败。</summary>
    /// <param name="snapshot">目标快照。</param>
    /// <param name="message">中文原因。</param>
    private static AiQuotaSnapshot Fail(AiQuotaSnapshot snapshot, string message)
    {
        snapshot.Succeeded = false;
        snapshot.ErrorMessage = message;
        snapshot.Windows = [];
        return snapshot;
    }

    /// <summary>把异常翻译成可直接展示的中文原因。</summary>
    /// <param name="exception">捕获到的异常。</param>
    private static string DescribeFailure(Exception exception) => exception switch
    {
        CdpProtocolException => "与浏览器的调试连接已中断，请确认浏览器仍在运行后重试。",
        TimeoutException => "读取 Gemini 额度超时，请稍后重试。",
        HttpRequestException => "访问 Gemini 用量页失败，请检查网络后重试。",
        _ => "读取 Gemini 额度时出现异常，请稍后重试。",
    };
}
