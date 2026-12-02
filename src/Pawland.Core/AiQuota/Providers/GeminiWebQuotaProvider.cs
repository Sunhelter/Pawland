using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Gemini Web 额度源（ADR-0007）。优先从已打开的 <c>gemini.google.com/usage</c> 页面只读提取；
/// 拿不到页面时用 DPAPI 保存过的会话检查会话是否仍然有效，失效则提示重新连接。
/// </summary>
/// <remarks>
/// <para>页面文案会随用户语言变化，因此不用固定标题做匹配：脚本按「含百分比 + 含时间点」
/// 找出每个额度块，块内第一行作为窗口标签（页面原文），含百分比的行取数值，含时间点的行取重置信息。
/// 该页面固定展示「已使用」（中英文均已验证），因此默认按已使用换算；
/// 只有行内明确写「剩余 / remaining」时才把数值直接当剩余量。</para>
/// <para>页面没有与语言无关的 <c>data-*</c> 或 aria 标识，class 名是构建期哈希，不能当选择器。</para>
/// </remarks>
public sealed class GeminiWebQuotaProvider : IAiQuotaProvider
{
    /// <summary>Gemini 用量页地址。</summary>
    public const string UsagePageUrl = "https://gemini.google.com/usage";

    /// <summary>Edge 的远程调试开关页面，出现在引导文案里。</summary>
    public const string RemoteDebuggingPage = "edge://inspect/#remote-debugging";

    /// <summary>按额度块提取页面信息的只读脚本。</summary>
    public const string UsagePageScript =
        """
        (() => {
          const timeRe = /\d{1,2}[:：]\d{2}/;
          const blocks = [];
          const seen = new Set();
          const walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
          let node;
          while ((node = walker.nextNode())) {
            const t = (node.textContent || '').trim();
            if (!t || !/\d\s*%/.test(t)) { continue; }
            let el = node.parentElement;
            let depth = 0;
            while (el && depth < 6) {
              const text = el.innerText || '';
              if (text.length < 400 && timeRe.test(text)) {
                if (!seen.has(text)) { seen.add(text); blocks.push(text); }
                break;
              }
              el = el.parentElement;
              depth++;
            }
          }
          const mail = document.querySelector('a[href^="mailto:"]');
          return {
            blocks: blocks,
            text: document.body ? document.body.innerText : '',
            email: mail ? mail.getAttribute('href') : ''
          };
        })()
        """;

    /// <summary>允许保存 Cookie 的域名（去掉前导点后比较）。</summary>
    private static readonly string[] AllowedCookieDomains = ["google.com", "gemini.google.com"];

    /// <summary>读取 Cookie 时限定的地址范围。</summary>
    private static readonly string[] CookieScopeUrls = ["https://gemini.google.com/"];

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

    /// <inheritdoc />
    /// <remarks>用量页是纯 DOM 渲染，没有可离线复用的额度接口，离开浏览器就拿不到新数据。</remarks>
    public bool BrowserOnly => true;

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

    /// <summary>解析页面脚本返回的额度块。</summary>
    /// <param name="valueJson">脚本返回值的 JSON 文本，形如 <c>{ blocks, text, email }</c>。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照；没有可用额度块时返回失败快照。</returns>
    public static AiQuotaSnapshot ParseUsagePayload(string? valueJson, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            FetchedAt = fetchedAt,
        };

        if (string.IsNullOrWhiteSpace(valueJson))
        {
            return Fail(snapshot, "没有读取到 Gemini 用量页内容，请确认页面已打开并加载完成。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(valueJson);
        }
        catch (JsonException)
        {
            return Fail(snapshot, "Gemini 用量页返回的内容无法解析。");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fail(snapshot, "Gemini 用量页返回的内容结构无法识别。");
            }

            var windows = new List<QuotaWindow>();

            if (root.TryGetProperty("blocks", out JsonElement blocks) && blocks.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement block in blocks.EnumerateArray())
                {
                    if (block.ValueKind == JsonValueKind.String
                        && ParseBlock(block.GetString(), fetchedAt) is QuotaWindow window)
                    {
                        windows.Add(window);
                    }
                }
            }

            if (windows.Count == 0)
            {
                return Fail(
                    snapshot,
                    $"未能从 Gemini 用量页识别到额度信息，请确认页面已完整加载（{UsagePageUrl}）后重试。");
            }

            string pageText = AiQuotaText.ReadString(root, "text");
            string email = AiQuotaText.ReadString(root, "email");
            if (email.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            {
                email = email["mailto:".Length..];
            }

            snapshot.Windows = windows;
            snapshot.PlanName = DetectPlan(pageText);
            snapshot.AccountLabel = AiQuotaText.MaskEmail(email.Length > 0 ? email : pageText);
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
            IChromiumCdpClient? client = await context.GetCdpAsync(cancellationToken).ConfigureAwait(false);
            if (client is not null)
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

            AiQuotaSnapshot snapshot = ParseUsagePayload(evaluation.ValueJson, now);
            if (!snapshot.Succeeded)
            {
                // 页面没加载完或结构异常时不覆盖已有会话，避免把可用的 Cookie 换成半成品。
                return snapshot;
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

    /// <summary>用已保存的会话检查登录状态；页面本身是前端渲染，后台拿不到额度数据。</summary>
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
                AiQuotaSession.Clear(_secretStore, SecretSlots.GeminiSession);
                return Failure(now, "Gemini 网页会话已失效，请在浏览器中重新打开用量页后再连接。");
            }

            Uri? finalUri = response.RequestMessage?.RequestUri;
            if (finalUri is not null
                && !string.Equals(finalUri.Host, "gemini.google.com", StringComparison.OrdinalIgnoreCase))
            {
                AiQuotaSession.Clear(_secretStore, SecretSlots.GeminiSession);
                return Failure(now, "Gemini 网页会话已失效（被重定向到登录页），请重新连接。");
            }

            if (!response.IsSuccessStatusCode)
            {
                return Failure(now, $"Gemini 用量页返回 HTTP {(int)response.StatusCode}，请稍后重试。");
            }

            // 页面是前端渲染的，后台 HTML 里没有额度数据，只能引导用户把页面打开。
            return Guidance(context, now);
        }
    }

    /// <summary>解析单个额度块：首行标题、含百分比的行、含时间点的行。</summary>
    /// <param name="blockText">块文本，行之间用换行分隔。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>额度窗口；块结构不符合预期时为 <see langword="null"/>。</returns>
    private static QuotaWindow? ParseBlock(string? blockText, DateTimeOffset fetchedAt)
    {
        if (string.IsNullOrWhiteSpace(blockText))
        {
            return null;
        }

        string[] lines = blockText
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();

        if (lines.Length < 2)
        {
            return null;
        }

        // 首行是窗口标题（页面原文，随界面语言变化）；标题本身不该带百分比或时间。
        string title = lines[0];
        if (title.Contains('%') || AiQuotaText.ContainsClock(title))
        {
            return null;
        }

        string? percentLine = null;
        double? percent = null;

        foreach (string line in lines)
        {
            if (AiQuotaText.TryReadPercent(line) is double value)
            {
                percentLine = line;
                percent = value;
                break;
            }
        }

        if (percentLine is null || percent is not double percentValue)
        {
            return null;
        }

        var window = new QuotaWindow
        {
            Label = title,
            // 该页面中英文都是「已使用 X%」，所以默认按已使用换算；
            // 只有明确写着「剩余 / remaining」时才把数值当作剩余量，避免未知语言下方向反转。
            RemainingPercent = AiQuotaText.MentionsRemaining(percentLine)
                ? Math.Clamp(percentValue, 0.0, 100.0)
                : 100.0 - Math.Clamp(percentValue, 0.0, 100.0),
        };

        foreach (string line in lines)
        {
            if (!AiQuotaText.ContainsClock(line)
                || !AiQuotaText.TryParseReset(line, fetchedAt, out DateTimeOffset at, out ResetTimePrecision precision))
            {
                continue;
            }

            window.ResetInText = line;
            window.ResetsAt = at;
            window.ResetPrecision = precision;

            TimeSpan countdown = at - fetchedAt;
            window.ResetCountdown = countdown > TimeSpan.Zero
                ? AiQuotaText.AlignDown(countdown, precision)
                : null;

            break;
        }

        return window;
    }

    /// <summary>从页面文本里识别套餐名。</summary>
    /// <param name="text">页面纯文本。</param>
    /// <returns>套餐名；识别不到时为空串。</returns>
    private static string DetectPlan(string text)
    {
        foreach (string rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();

            // 页面上的套餐名是单独一行（Pro / PRO），先按整行认，避免误命中正文里的单词。
            if (line is "Pro" or "PRO")
            {
                return "Pro";
            }

            if (line.Contains("Google AI Ultra", StringComparison.OrdinalIgnoreCase))
            {
                return "Google AI Ultra";
            }

            if (line.Contains("Google AI Pro", StringComparison.OrdinalIgnoreCase))
            {
                return "Google AI Pro";
            }

            if (line.Contains("Gemini Advanced", StringComparison.OrdinalIgnoreCase))
            {
                return "Gemini Advanced";
            }
        }

        return string.Empty;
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
