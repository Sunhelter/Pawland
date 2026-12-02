using System.Globalization;
using System.Text;
using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// WorkBuddy（含 CodeBuddy）额度源（ADR-0007）。两条路径并存：
/// 有缓存会话时直接后台请求积分汇总接口；没有会话或接口返回 401 时，通过 CDP
/// 从已登录页面取会话并重试，仍失败才提示用户重新连接。
/// </summary>
/// <remarks>
/// <para>汇总接口虽然用 POST，但语义是「查询当前用户的资源汇总」，不改变站点数据；
/// 这是 ADR-0007 明确允许的读路径。</para>
/// <para>积分明细按套餐类型分组成窗口：<c>plan_base</c> 套餐基础、<c>plan_bonus</c> 加赠、
/// <c>addon</c> 加量包、<c>benefit</c> 赠送，单位统一为「积分」。</para>
/// </remarks>
public sealed class WorkBuddyQuotaProvider : IAiQuotaProvider
{
    /// <summary>默认站点根地址。</summary>
    public const string DefaultSiteUrl = "https://www.workbuddy.cn";

    /// <summary>积分汇总接口路径。</summary>
    public const string SummaryApiPath = "/billing/meter/get-user-resource-summary";

    /// <summary>用量页地址，出现在引导文案里。</summary>
    public const string UsagePageUrl = "https://www.workbuddy.cn/profile/plans-usage#usage-detail";

    /// <summary>Edge 的远程调试开关页面。</summary>
    public const string RemoteDebuggingPage = "edge://inspect/#remote-debugging";

    /// <summary>额度单位。</summary>
    public const string CreditUnit = "积分";

    /// <summary>在已登录页面内调用同源汇总接口的只读脚本。</summary>
    public const string UsageFetchScript =
        "(async () => { const response = await fetch('" + SummaryApiPath + "', { method: 'POST',"
        + " credentials: 'include', headers: { 'content-type': 'application/json' }, body: '{}' });"
        + " const text = await response.text();"
        + " return { status: response.status, body: text }; })()";

    /// <summary>读取页面文本的只读脚本，作为接口调用失败时的兜底。</summary>
    public const string PageTextScript =
        "(() => ({ text: document.body ? document.body.innerText : '' }))()";

    /// <summary>读取 Cookie 时限定的地址范围。</summary>
    private static readonly string[] CookieScopeUrls =
    [
        "https://www.workbuddy.cn/",
        "https://www.codebuddy.cn/",
    ];

    /// <summary>候选的套餐数组字段名。</summary>
    private static readonly string[] PackageArrayNames = ["Packages", "packages"];

    /// <summary>候选的积分分组数组字段名。</summary>
    private static readonly string[] CreditGroupArrayNames = ["CreditGroups", "creditGroups"];

    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;

    /// <summary>构造 WorkBuddy 额度源。</summary>
    /// <param name="secretStore">凭据存储，会话写入 <see cref="SecretSlots.WorkBuddySession"/>。</param>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    public WorkBuddyQuotaProvider(ISecretStore secretStore, HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(secretStore);
        ArgumentNullException.ThrowIfNull(httpClient);

        _secretStore = secretStore;
        _httpClient = httpClient;
    }

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.WorkBuddy;

    /// <inheritdoc />
    public string DisplayName => "WorkBuddy";

    /// <summary>判断地址是否为 WorkBuddy / CodeBuddy 的用量相关页面。</summary>
    /// <param name="uri">页面地址。</param>
    /// <returns>命中 <c>workbuddy.cn/profile/plans-usage</c> 或 <c>codebuddy.cn</c> 下任意页面时为 <see langword="true"/>。</returns>
    public static bool IsUsagePage(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri)
        {
            return false;
        }

        string host = uri.Host;
        if (IsHost(host, "codebuddy.cn"))
        {
            return true;
        }

        return IsHost(host, "workbuddy.cn")
            && uri.AbsolutePath.StartsWith("/profile/plans-usage", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>解析积分汇总接口的响应。</summary>
    /// <param name="json">响应正文，可以为 <see langword="null"/>。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照；没有可解析的积分明细时返回失败快照。</returns>
    public static AiQuotaSnapshot ParseResourceSummary(string? json, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
            FetchedAt = fetchedAt,
        };

        if (string.IsNullOrWhiteSpace(json))
        {
            return Fail(snapshot, "WorkBuddy 额度接口没有返回内容。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return Fail(snapshot, "WorkBuddy 额度接口返回的数据不是合法 JSON，接口结构可能已变更。");
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Fail(snapshot, "WorkBuddy 额度接口返回的数据结构无法识别。");
            }

            // 常见包装：{ "code": 0, "data": { ... } }。
            if (AiQuotaText.TryGetProperty(root, "data", out JsonElement data)
                && data.ValueKind == JsonValueKind.Object)
            {
                root = data;
            }

            snapshot.PlanName = AiQuotaText.ReadString(
                root,
                "SubscriptionPackageName",
                "subscriptionPackageName",
                "PlanName",
                "planName",
                "PackageName");

            var windows = new List<QuotaWindow>();
            var labelCounts = new Dictionary<string, int>(StringComparer.Ordinal);

            AppendPackages(root, PackageArrayNames, windows, labelCounts);
            AppendPackages(root, CreditGroupArrayNames, windows, labelCounts);

            if (windows.Count == 0)
            {
                return Fail(snapshot, "未能从 WorkBuddy 额度接口解析到积分额度，接口结构可能已变更。");
            }

            snapshot.Windows = windows;
            return snapshot;
        }
    }

    /// <summary>解析用量页文本，作为接口不可用时的兜底。</summary>
    /// <param name="text">页面纯文本，可以为 <see langword="null"/>。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照；没有识别到积分信息时返回失败快照。</returns>
    public static AiQuotaSnapshot ParseUsagePageText(string? text, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
            FetchedAt = fetchedAt,
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail(snapshot, "没有读取到 WorkBuddy 用量页内容，请确认页面已打开并加载完成。");
        }

        var windows = new List<QuotaWindow>();
        string? planName = null;

        foreach (string rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (planName is null && line.Contains("套餐", StringComparison.Ordinal))
            {
                planName = line.Length <= 40 ? line : line[..40];
            }

            if (!line.Contains(CreditUnit, StringComparison.Ordinal))
            {
                continue;
            }

            double? percent = AiQuotaText.TryReadPercent(line);
            if (percent is double percentValue)
            {
                double? remaining = AiQuotaText.ToRemainingPercent(line, percentValue);
                if (remaining is not null)
                {
                    windows.Add(new QuotaWindow
                    {
                        Label = "积分余额",
                        RemainingPercent = Math.Clamp(remaining.Value, 0.0, 100.0),
                    });
                }

                continue;
            }

            double? amount = AiQuotaText.TryReadAmount(line);
            if (amount is not double amountValue)
            {
                continue;
            }

            var window = new QuotaWindow
            {
                Label = ResolvePageLabel(line),
                RemainingAmount = amountValue,
                Unit = CreditUnit,
            };

            string? resetText = AiQuotaText.ExtractResetText(line);
            if (resetText is not null)
            {
                window.ResetInText = resetText;
                window.ResetsAt = AiQuotaText.TryParseResetAt(resetText, fetchedAt);
            }

            windows.Add(window);

            if (windows.Count >= 6)
            {
                break;
            }
        }

        if (windows.Count == 0)
        {
            return Fail(snapshot, $"未能从 WorkBuddy 用量页识别到积分信息，请确认页面已加载（{UsagePageUrl}）。");
        }

        snapshot.PlanName = planName ?? string.Empty;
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
            WebSessionPayload? session = AiQuotaSession.Load(_secretStore, SecretSlots.WorkBuddySession);
            bool sessionExpired = false;
            AiQuotaSnapshot? sessionFailure = null;

            if (session is not null)
            {
                (AiQuotaSnapshot? cached, sessionExpired) = await FetchWithSessionAsync(session, now, cancellationToken)
                    .ConfigureAwait(false);

                if (cached is not null && cached.Succeeded)
                {
                    return cached;
                }

                sessionFailure = cached;
            }

            if (context.Cdp is IChromiumCdpClient client)
            {
                AiQuotaSnapshot? live = await FetchFromBrowserAsync(client, now, cancellationToken).ConfigureAwait(false);
                if (live is not null)
                {
                    return live;
                }
            }

            if (sessionExpired)
            {
                return Failure(now, "WorkBuddy 网页会话已失效，请在浏览器中重新打开用量页后再连接。");
            }

            return sessionFailure ?? Guidance(context, now);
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
    public void Disconnect() => AiQuotaSession.Clear(_secretStore, SecretSlots.WorkBuddySession);

    /// <summary>用缓存会话请求积分汇总接口。</summary>
    /// <param name="session">缓存的会话。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>快照与「会话是否已失效」标记；快照为 <see langword="null"/> 表示需要走 CDP 路径。</returns>
    private async Task<(AiQuotaSnapshot? Snapshot, bool SessionExpired)> FetchWithSessionAsync(
        WebSessionPayload session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, ResolveSummaryApiUri(session.BaseUrl));
        request.Headers.TryAddWithoutValidation("Cookie", session.CookieHeader);
        request.Headers.TryAddWithoutValidation("Accept", "application/json");
        request.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            return (Failure(now, "访问 WorkBuddy 额度接口失败，请检查网络后重试。"), false);
        }

        using (response)
        {
            if (response.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                return (null, true);
            }

            if (!response.IsSuccessStatusCode)
            {
                return (Failure(now, $"WorkBuddy 额度接口返回 HTTP {(int)response.StatusCode}，请稍后重试。"), false);
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            AiQuotaSnapshot snapshot = ParseResourceSummary(body, now);
            if (snapshot.Succeeded && session.AccountLabel.Length > 0)
            {
                snapshot.AccountLabel = session.AccountLabel;
            }

            return (snapshot, false);
        }
    }

    /// <summary>通过 CDP 从已登录页面取会话，并在页面内直接调用汇总接口。</summary>
    /// <param name="client">CDP 客户端。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>采集结果；没有匹配页面时返回 <see langword="null"/>。</returns>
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
            IReadOnlyList<ChromiumCookie> cookies = await client
                .GetCookiesAsync(session, CookieScopeUrls, cancellationToken)
                .ConfigureAwait(false);

            string siteHost = target.TryGetUri(out Uri? pageUri) && pageUri is not null
                ? pageUri.Host
                : "www.workbuddy.cn";
            string cookieHeader = CdpPageFinder.BuildCookieHeader(cookies, siteHost, suffixMatch: true);

            AiQuotaSnapshot? snapshot = await FetchSummaryInsidePageAsync(client, session, now, cancellationToken)
                .ConfigureAwait(false);

            if (snapshot is null)
            {
                snapshot = await FetchPageTextAsync(client, session, now, cancellationToken).ConfigureAwait(false);
            }

            if (snapshot is null)
            {
                return Failure(now, "未能从 WorkBuddy 页面读取到积分额度，请刷新页面后重试。");
            }

            if (cookieHeader.Length > 0)
            {
                AiQuotaSession.Save(_secretStore, SecretSlots.WorkBuddySession, new WebSessionPayload
                {
                    CookieHeader = cookieHeader,
                    AccountLabel = snapshot.AccountLabel,
                    BaseUrl = $"https://{siteHost}",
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

    /// <summary>在页面内调用同源汇总接口并解析结果。</summary>
    /// <param name="client">CDP 客户端。</param>
    /// <param name="session">已附加的会话。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>快照；接口不可用或返回非 2xx 时为 <see langword="null"/>，交给页面文本兜底。</returns>
    private static async Task<AiQuotaSnapshot?> FetchSummaryInsidePageAsync(
        IChromiumCdpClient client,
        IChromiumCdpSession session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ChromiumEvaluationResult evaluation = await client
            .EvaluateAsync(session, UsageFetchScript, cancellationToken)
            .ConfigureAwait(false);

        if (!evaluation.Succeeded || string.IsNullOrWhiteSpace(evaluation.ValueJson))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(evaluation.ValueJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("status", out JsonElement statusElement)
                || !statusElement.TryGetInt32(out int status)
                || status is < 200 or >= 300)
            {
                return null;
            }

            string body = root.TryGetProperty("body", out JsonElement bodyElement)
                && bodyElement.ValueKind == JsonValueKind.String
                ? bodyElement.GetString() ?? string.Empty
                : string.Empty;

            AiQuotaSnapshot snapshot = ParseResourceSummary(body, now);
            return snapshot.Succeeded ? snapshot : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>读取页面文本并解析积分信息。</summary>
    /// <param name="client">CDP 客户端。</param>
    /// <param name="session">已附加的会话。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    private static async Task<AiQuotaSnapshot?> FetchPageTextAsync(
        IChromiumCdpClient client,
        IChromiumCdpSession session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ChromiumEvaluationResult evaluation = await client
            .EvaluateAsync(session, PageTextScript, cancellationToken)
            .ConfigureAwait(false);

        if (!evaluation.Succeeded || string.IsNullOrWhiteSpace(evaluation.ValueJson))
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(evaluation.ValueJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string text = AiQuotaText.ReadString(document.RootElement, "text");
            AiQuotaSnapshot snapshot = ParseUsagePageText(text, now);
            return snapshot.Succeeded ? snapshot : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>根据会话来源决定汇总接口地址，CodeBuddy 用户请求自己的域名。</summary>
    /// <param name="baseUrl">会话保存时的站点根地址。</param>
    private static Uri ResolveSummaryApiUri(string? baseUrl)
    {
        if (!string.IsNullOrWhiteSpace(baseUrl)
            && Uri.TryCreate(baseUrl, UriKind.Absolute, out Uri? siteUri)
            && IsHost(siteUri.Host, "codebuddy.cn"))
        {
            return new Uri(siteUri, SummaryApiPath);
        }

        return new Uri(DefaultSiteUrl + SummaryApiPath, UriKind.Absolute);
    }

    /// <summary>把套餐数组追加成额度窗口。</summary>
    /// <param name="root">响应根对象。</param>
    /// <param name="arrayNames">候选数组字段名。</param>
    /// <param name="windows">目标窗口列表。</param>
    /// <param name="labelCounts">标签重名计数，用于区分同类多项。</param>
    private static void AppendPackages(
        JsonElement root,
        string[] arrayNames,
        List<QuotaWindow> windows,
        Dictionary<string, int> labelCounts)
    {
        JsonElement array = default;
        bool found = false;

        foreach (string name in arrayNames)
        {
            if (AiQuotaText.TryGetProperty(root, name, out JsonElement candidate)
                && candidate.ValueKind == JsonValueKind.Array)
            {
                array = candidate;
                found = true;
                break;
            }
        }

        if (!found)
        {
            return;
        }

        foreach (JsonElement item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            double? remaining = AiQuotaText.ReadNumber(
                item,
                "Remaining",
                "remaining",
                "RemainingCredit",
                "remainingCredit",
                "RemainCredit",
                "RemainingAmount",
                "remainingAmount",
                "Balance",
                "balance",
                "Credit",
                "credit");

            double? total = AiQuotaText.ReadNumber(
                item,
                "Total",
                "total",
                "TotalCredit",
                "totalCredit",
                "TotalAmount",
                "totalAmount",
                "Quota",
                "quota");

            if (remaining is null)
            {
                double? used = AiQuotaText.ReadNumber(item, "Used", "used", "Consumed", "consumed", "UsedCredit", "usedCredit");
                if (used is double usedValue && total is double totalValue)
                {
                    remaining = Math.Max(totalValue - usedValue, 0.0);
                }
            }

            if (remaining is not double remainingValue || !double.IsFinite(remainingValue))
            {
                continue;
            }

            string type = AiQuotaText.ReadString(
                item,
                "PackageType",
                "packageType",
                "GroupType",
                "groupType",
                "Type",
                "type",
                "Category",
                "category");

            string name = AiQuotaText.ReadString(
                item,
                "PackageName",
                "packageName",
                "Name",
                "name",
                "Title",
                "title");

            string label = MapPackageLabel(type, name);
            labelCounts.TryGetValue(label, out int count);
            labelCounts[label] = count + 1;
            if (count > 0)
            {
                label = string.Create(CultureInfo.InvariantCulture, $"{label} {count + 1}");
            }

            var window = new QuotaWindow
            {
                Label = label,
                RemainingAmount = remainingValue,
                Unit = CreditUnit,
            };

            if (total is double totalValueForPercent && totalValueForPercent > 0)
            {
                window.RemainingPercent = Math.Clamp(remainingValue / totalValueForPercent * 100.0, 0.0, 100.0);
            }

            window.ResetsAt = AiQuotaText.ReadTimestamp(
                item,
                "ExpireAt",
                "expireAt",
                "ExpiresAt",
                "expiresAt",
                "EndTime",
                "endTime",
                "ValidUntil",
                "validUntil");

            windows.Add(window);
        }
    }

    /// <summary>把套餐类型映射成中文标签，类型未知时退回接口给的名称。</summary>
    /// <param name="type">套餐类型，例如 <c>plan_base</c>。</param>
    /// <param name="name">接口给出的名称。</param>
    private static string MapPackageLabel(string? type, string? name)
    {
        string normalized = type?.Trim().ToLowerInvariant() ?? string.Empty;

        switch (normalized)
        {
            case "plan_base":
                return "套餐基础额度";
            case "plan_bonus":
                return "加赠额度";
            case "addon":
            case "plan_addon":
            case "add_on":
                return "加量包";
            case "benefit":
                return "赠送额度";
            default:
                return string.IsNullOrWhiteSpace(name) ? "其他额度" : name.Trim();
        }
    }

    /// <summary>从页面文案里挑一个合适的窗口标签。</summary>
    /// <param name="line">命中的文本行。</param>
    private static string ResolvePageLabel(string line)
    {
        if (line.Contains("加赠", StringComparison.Ordinal))
        {
            return "加赠额度";
        }

        if (line.Contains("加量", StringComparison.Ordinal))
        {
            return "加量包";
        }

        if (line.Contains("赠送", StringComparison.Ordinal))
        {
            return "赠送额度";
        }

        return "积分余额";
    }

    /// <summary>生成「怎么让采集跑起来」的中文引导。</summary>
    /// <param name="context">采集上下文。</param>
    /// <param name="now">当前时刻。</param>
    private static AiQuotaSnapshot Guidance(AiQuotaFetchContext context, DateTimeOffset now)
    {
        string prefix = context.Cdp is null
            ? context.CdpUnavailableReason + (context.CdpUnavailableReason.Length > 0 ? " " : string.Empty)
            : "未找到已登录的 WorkBuddy 页面。";

        return Failure(
            now,
            $"{prefix}请在浏览器中打开 {UsagePageUrl} 并在 {RemoteDebuggingPage} 开启远程调试后重试。");
    }

    /// <summary>判断主机名是否属于某个站点（允许 <c>www.</c> 前缀）。</summary>
    /// <param name="host">页面主机名。</param>
    /// <param name="domain">站点主域，例如 <c>workbuddy.cn</c>。</param>
    private static bool IsHost(string host, string domain)
        => string.Equals(host, domain, StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "www." + domain, StringComparison.OrdinalIgnoreCase);

    /// <summary>构造失败快照。</summary>
    /// <param name="now">快照时刻。</param>
    /// <param name="message">中文原因。</param>
    private static AiQuotaSnapshot Failure(DateTimeOffset now, string message) => Fail(
        new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            DisplayName = "WorkBuddy",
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
        TimeoutException => "读取 WorkBuddy 额度超时，请稍后重试。",
        HttpRequestException => "访问 WorkBuddy 额度接口失败，请检查网络后重试。",
        _ => "读取 WorkBuddy 额度时出现异常，请稍后重试。",
    };
}
