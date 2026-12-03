using System.Globalization;
using System.Net;
using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Security;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// DeepSeek Web 额度源（ADR-0007 变更记录）。从已打开的用量页只读取出页面存在
/// <c>localStorage.userToken</c> 里的 Bearer 凭据，再用同源只读 GET 读取账户余额与时段用量。
/// </summary>
/// <remarks>
/// <para>接口路径、字段名与凭据位置均由 2026-12-02 与真实页面联调确认，不依赖 DOM 猜测。
/// 凭据只写 <see cref="SecretSlots.DeepSeekWebSession"/>，不进入配置或缓存文件。</para>
/// <para>所有解析都拆成静态纯函数，离线单测直接使用联调得到的脱敏响应样本。</para>
/// </remarks>
public sealed class DeepSeekWebQuotaProvider : IAiQuotaProvider
{
    public const string SiteUrl = "https://platform.deepseek.com";

    /// <summary>用量页地址，供「添加账号」自动打开页面与连接器匹配调试目标。</summary>
    public const string UsagePageUrl = "https://platform.deepseek.com/usage";

    public const string SummaryApiPath = "/api/v0/users/get_user_summary";

    /// <summary>按 API Key 统计请求与 Token 数的接口路径。</summary>
    public const string AmountApiPath = "/api/v0/usage/by_api_key/amount";

    /// <summary>按 API Key 统计消费金额的接口路径。</summary>
    public const string CostApiPath = "/api/v0/usage/by_api_key/cost";

    /// <summary>
    /// 读取页面会话的只读脚本。页面把 Bearer 凭据放在 <c>localStorage.userToken</c>，
    /// 这里只读取该键，不写回也不触碰其他存储。
    /// </summary>
    public const string TokenScript =
        "(() => { const token = localStorage.getItem('userToken'); return typeof token === 'string' ? token : ''; })()";

    /// <summary>凭据长度上限，避免把异常内容写入凭据存储。</summary>
    private const int MaxTokenLength = 4096;

    /// <summary>窗口数量上限，避免接口异常膨胀时把卡片撑爆。</summary>
    private const int MaxWindowCount = 40;

    private static readonly TimeSpan OneDay = TimeSpan.FromDays(1.0);

    private readonly ISecretStore _secretStore;
    private readonly HttpClient _httpClient;

    /// <param name="secretStore">凭据存储，会话写入 <see cref="SecretSlots.DeepSeekWebSession"/>。</param>
    /// <param name="httpClient">注入的 HTTP 客户端，本类不负责释放。</param>
    public DeepSeekWebQuotaProvider(ISecretStore secretStore, HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(secretStore);
        ArgumentNullException.ThrowIfNull(httpClient);

        _secretStore = secretStore;
        _httpClient = httpClient;
    }

    /// <summary>判断接口是否明确拒绝凭据（联调确认的错误码 40002 / Missing Token）。</summary>
    /// <returns>凭据被拒绝时为 <see langword="true"/>。</returns>
    public static bool IsSessionRejected(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            // 40002 = 没带令牌，40003 = 带了但无效；两种都只能由用户重新连接解决。
            if (AiQuotaText.ReadNumber(root, "code") is double code && code is 40002.0 or 40003.0)
            {
                return true;
            }

            string message = AiQuotaText.ReadString(root, "msg");
            return message.Contains("Missing Token", StringComparison.OrdinalIgnoreCase)
                || message.Contains("Authorization Failed", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.DeepSeekWeb;

    /// <inheritdoc />
    public string DisplayName => "DeepSeek";

    /// <summary>判断地址是否为 DeepSeek 用量页。</summary>
    /// <returns>命中 <c>platform.deepseek.com/usage</c> 时为 <see langword="true"/>。</returns>
    public static bool IsUsagePage(Uri uri)
        => uri is not null
            && uri.IsAbsoluteUri
            && string.Equals(uri.Host, "platform.deepseek.com", StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.AbsolutePath.TrimEnd('/'), "/usage", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 把页面 <c>localStorage.userToken</c> 的值解析成裸令牌。
    /// </summary>
    /// <remarks>
    /// 页面存的是带包装的 JSON 对象（实测 2026-12-03：<c>{"value":"…","__version":"0"}</c>），
    /// 整段当作 Bearer 发出去会被判 <c>code = 40003 Authorization Failed</c>。
    /// 只认裸令牌与这种 <c>value</c> 包装，其他结构一律按读不到处理，不猜。
    /// </remarks>
    /// <param name="raw">页面读到的原始文本。</param>
    /// <returns>裸令牌；没有可用令牌时为空串。</returns>
    public static string ParseTokenValue(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string text = raw.Trim();
        if (text[0] != '{')
        {
            return text;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? AiQuotaText.ReadString(document.RootElement, "value").Trim()
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// 按页面实际使用的时区计算「今天」的查询区间：<c>start</c> 为当地零点，<c>end</c> 为次日零点，
    /// <c>tz</c> 为与 UTC 的秒差（GMT+8 为 28800）。
    /// </summary>
    /// <param name="now">当前时刻，其偏移量即页面所在时区。</param>
    /// <returns>Unix 秒级起止时刻与时区秒数。</returns>
    public static (long Start, long End, int Tz) BuildRange(DateTimeOffset now)
    {
        var midnight = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, now.Offset);
        return (midnight.ToUnixTimeSeconds(), midnight.AddDays(1).ToUnixTimeSeconds(), (int)now.Offset.TotalSeconds);
    }

    /// <summary>
    /// 把三个只读接口的响应合成一个快照。三个响应缺一不可：
    /// 余额来自汇总接口，时段用量来自 amount 与 cost 两个接口。
    /// </summary>
    /// <param name="summaryJson">账户汇总接口响应。</param>
    /// <param name="amountJson">请求与 Token 统计接口响应。</param>
    /// <param name="costJson">消费金额统计接口响应。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照；任一响应缺失、报错或无可用窗口时返回失败快照。</returns>
    public static AiQuotaSnapshot ParseSnapshot(
        string? summaryJson,
        string? amountJson,
        string? costJson,
        DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = NewSnapshot(fetchedAt);

        if (string.IsNullOrWhiteSpace(summaryJson)
            || string.IsNullOrWhiteSpace(amountJson)
            || string.IsNullOrWhiteSpace(costJson))
        {
            return Fail(snapshot, "DeepSeek 额度接口没有返回完整内容，请稍后重试。");
        }

        var windows = new List<QuotaWindow>();

        try
        {
            using JsonDocument summary = JsonDocument.Parse(summaryJson);
            using JsonDocument amount = JsonDocument.Parse(amountJson);
            using JsonDocument cost = JsonDocument.Parse(costJson);

            if (!TryReadBizData(summary.RootElement, out JsonElement summaryBiz)
                || !TryReadBizData(amount.RootElement, out JsonElement amountBiz)
                || !TryReadBizData(cost.RootElement, out JsonElement costBiz))
            {
                return Fail(snapshot, "DeepSeek 额度接口返回了错误码，请确认用量页仍处于登录状态。");
            }

            AppendWalletWindows(summaryBiz, windows);
            AppendCostTotals(summaryBiz, "累计消费金额", windows);
            AppendUsageWindows(amountBiz, costBiz, windows);
        }
        catch (JsonException)
        {
            return Fail(snapshot, "DeepSeek 额度接口返回的数据不是合法 JSON，接口结构可能已变更。");
        }
        catch (ArgumentException)
        {
            return Fail(snapshot, "DeepSeek 额度接口返回的数据无法识别。");
        }

        if (windows.Count == 0)
        {
            return Fail(snapshot, "DeepSeek 额度接口没有返回可用的余额或用量数据。");
        }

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
        (long start, long end, int tz) = BuildRange(now);

        try
        {
            string? token = ReadToken();
            bool hadToken = token is not null;
            bool cachedRejected = false;

            if (token is not null)
            {
                (AiQuotaSnapshot? cached, bool rejected) = await FetchWithTokenAsync(
                        token, start, end, tz, now, cancellationToken)
                    .ConfigureAwait(false);

                if (cached is not null)
                {
                    return cached;
                }

                cachedRejected = rejected;
            }

            // 缓存凭据被拒也不能立刻判死刑：用户可能已在浏览器重新登录，
            // 先用「添加账号」的这次采集取一次新凭据；取不到或新凭据也被拒时保留原值，只报失效。
            IChromiumCdpClient? client = await context.GetCdpAsync(cancellationToken).ConfigureAwait(false);
            if (client is not null)
            {
                string? fresh = await ReadTokenFromBrowserAsync(client, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(fresh))
                {
                    string trimmed = fresh.Trim();
                    if (trimmed.Length is > 0 and <= MaxTokenLength)
                    {
                        (AiQuotaSnapshot? live, bool liveRejected) = await FetchWithTokenAsync(
                                trimmed, start, end, tz, now, cancellationToken)
                            .ConfigureAwait(false);
                        if (live is not null)
                        {
                            // 采集成功后才写槽，避免无效凭据来回写入/删除。
                            WriteToken(trimmed);
                            return live;
                        }

                        if (liveRejected)
                        {
                            // 新取的凭据也被拒：不覆盖已保存的会话，只报失效原因，
                            // 由用户决定是在设置页重新连接还是主动「断开会话」。
                            return Failure(now, $"DeepSeek 网页会话已失效，{AiQuotaSession.ExpiredHint}");
                        }

                        // 新凭据本身有效，只是这次接口瞬时失败：不写也不删缓存。
                        return Failure(now, "DeepSeek 额度接口暂时不可用，请稍后重试。");
                    }
                }
            }

            if (cachedRejected)
            {
                // 只报失效，不动凭据槽位：清槽的入口只有用户主动「断开会话」。
                return Failure(now, $"DeepSeek 网页会话已失效，{AiQuotaSession.ExpiredHint}");
            }

            return hadToken
                ? Failure(now, $"DeepSeek 额度接口暂时不可用，请稍后重试。若会话已失效，{AiQuotaSession.ExpiredHint}")
                : Guidance(context, now);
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
    public void Disconnect() => ClearToken();

    /// <summary>用缓存或刚取到的 Bearer 凭据并行请求三个只读接口。</summary>
    /// <param name="token">页面会话凭据。</param>
    /// <param name="start">区间起点（Unix 秒）。</param>
    /// <param name="end">区间终点（Unix 秒）。</param>
    /// <param name="tz">时区秒数。</param>
    /// <param name="now">快照时刻。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功快照，以及接口是否明确拒绝了凭据。</returns>
    private async Task<(AiQuotaSnapshot? Snapshot, bool SessionRejected)> FetchWithTokenAsync(
        string token,
        long start,
        long end,
        int tz,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        string amountUri = $"{SiteUrl}{AmountApiPath}?start={start}&end={end}&tz={tz}";
        string costUri = $"{SiteUrl}{CostApiPath}?start={start}&end={end}&tz={tz}";

        Task<(string? Body, bool SessionRejected)> summaryTask =
            GetJsonAsync($"{SiteUrl}{SummaryApiPath}", token, cancellationToken);
        Task<(string? Body, bool SessionRejected)> amountTask =
            GetJsonAsync(amountUri, token, cancellationToken);
        Task<(string? Body, bool SessionRejected)> costTask =
            GetJsonAsync(costUri, token, cancellationToken);

        await Task.WhenAll(summaryTask, amountTask, costTask).ConfigureAwait(false);

        (string? summaryBody, bool summaryRejected) = await summaryTask.ConfigureAwait(false);
        (string? amountBody, bool amountRejected) = await amountTask.ConfigureAwait(false);
        (string? costBody, bool costRejected) = await costTask.ConfigureAwait(false);

        bool rejected = summaryRejected || amountRejected || costRejected;

        AiQuotaSnapshot snapshot = ParseSnapshot(summaryBody, amountBody, costBody, now);
        return snapshot.Succeeded ? (snapshot, false) : (null, rejected);
    }

    /// <summary>只读 GET 一个同源接口；HTTP 401 与响应体错误码都视为凭据被拒。</summary>
    /// <param name="uri">接口地址。</param>
    /// <param name="token">Bearer 凭据。</param>
    /// <param name="cancellationToken">调用方取消令牌。</param>
    /// <returns>响应正文与「凭据是否被拒」标记；网络异常返回空正文。</returns>
    private async Task<(string? Body, bool SessionRejected)> GetJsonAsync(
        string uri,
        string token,
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
            request.Headers.TryAddWithoutValidation("Accept", "application/json");

            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return (null, true);
            }

            return response.IsSuccessStatusCode
                ? (body, IsSessionRejected(body))
                : (null, false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient 自身超时抛的是 TaskCanceledException，不想被误判成默认失败。
            throw new TimeoutException("读取 DeepSeek 额度接口超时。");
        }
        catch (HttpRequestException)
        {
            return (null, false);
        }
    }

    /// <summary>从已打开的用量页只读取出会话凭据，不写页面、不导航、不关闭标签页。</summary>
    /// <param name="client">CDP 客户端。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>凭据文本；没有页面或页面未登录时返回 <see langword="null"/>。</returns>
    private static async Task<string?> ReadTokenFromBrowserAsync(
        IChromiumCdpClient client,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<ChromiumTargetInfo> targets = await client.GetTargetsAsync(cancellationToken).ConfigureAwait(false);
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
                .EvaluateAsync(session, TokenScript, cancellationToken)
                .ConfigureAwait(false);

            if (!evaluation.Succeeded || string.IsNullOrWhiteSpace(evaluation.ValueJson))
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(evaluation.ValueJson);
            string raw = document.RootElement.ValueKind == JsonValueKind.String
                ? document.RootElement.GetString() ?? string.Empty
                : string.Empty;
            string token = ParseTokenValue(raw);
            return token.Length == 0 ? null : token;
        }
        catch (JsonException)
        {
            return null;
        }
        finally
        {
            await CdpSessionCleanup.DetachQuietlyAsync(client, session).ConfigureAwait(false);
        }
    }

    /// <summary>读取凭据槽位；读取失败按未配置处理。</summary>
    private string? ReadToken()
    {
        try
        {
            string? token = _secretStore.ReadString(SecretSlots.DeepSeekWebSession);
            return string.IsNullOrWhiteSpace(token) || token.Length > MaxTokenLength ? null : token.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>写入凭据槽位；写入失败不影响本次采集。</summary>
    private void WriteToken(string token)
    {
        try
        {
            string trimmed = token.Trim();
            if (trimmed.Length > 0 && trimmed.Length <= MaxTokenLength)
            {
                _secretStore.WriteString(SecretSlots.DeepSeekWebSession, trimmed);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 凭据写不进去时仍能完成本次采集，只是下次需要重新从页面取。
        }
    }

    /// <summary>删除失效凭据；删除失败不影响返回的错误文案。</summary>
    private void ClearToken()
    {
        try
        {
            _secretStore.Delete(SecretSlots.DeepSeekWebSession);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 忽略存储层异常。
        }
    }

    /// <summary>判断接口的 <c>code</c> / <c>biz_code</c> 是否为 0，并取出 <c>biz_data</c>。</summary>
    /// <param name="root">响应根对象。</param>
    /// <param name="bizData">成功时的业务数据对象。</param>
    private static bool TryReadBizData(JsonElement root, out JsonElement bizData)
    {
        bizData = default;

        if (root.ValueKind != JsonValueKind.Object
            || AiQuotaText.ReadNumber(root, "code") is not double code
            || code != 0.0
            || !AiQuotaText.TryGetProperty(root, "data", out JsonElement data)
            || data.ValueKind != JsonValueKind.Object
            || AiQuotaText.ReadNumber(data, "biz_code") is not double bizCode
            || bizCode != 0.0)
        {
            return false;
        }

        if (!AiQuotaText.TryGetProperty(data, "biz_data", out bizData) || bizData.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        return true;
    }

    /// <summary>把汇总接口里的充值与赠送钱包、累计消费转成余额窗口。</summary>
    /// <param name="bizData">汇总接口的业务数据。</param>
    /// <param name="windows">目标窗口列表。</param>
    private static void AppendWalletWindows(JsonElement bizData, List<QuotaWindow> windows)
    {
        AppendWalletGroup(bizData, "normal_wallets", "充值余额", windows);
        AppendWalletGroup(bizData, "bonus_wallets", "赠送余额", windows);
    }

    /// <param name="bizData">业务数据。</param>
    /// <param name="field">钱包数组字段名。</param>
    /// <param name="label">窗口标签。</param>
    /// <param name="windows">目标窗口列表。</param>
    private static void AppendWalletGroup(
        JsonElement bizData,
        string field,
        string label,
        List<QuotaWindow> windows)
    {
        if (!AiQuotaText.TryGetProperty(bizData, field, out JsonElement wallets)
            || wallets.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement wallet in wallets.EnumerateArray())
        {
            if (wallet.ValueKind != JsonValueKind.Object
                || ReadFiniteNumber(AiQuotaText.ReadNumber(wallet, "balance")) is not double balance)
            {
                continue;
            }

            string currency = AiQuotaText.ReadString(wallet, "currency");
            AddWindow(windows, new QuotaWindow
            {
                Label = label,
                RemainingAmount = balance,
                Unit = currency,
            });
        }
    }

    private static void AppendCostTotals(JsonElement bizData, string label, List<QuotaWindow> windows)
    {
        if (!AiQuotaText.TryGetProperty(bizData, "total_costs", out JsonElement totals)
            || totals.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement total in totals.EnumerateArray())
        {
            if (total.ValueKind != JsonValueKind.Object
                || ReadFiniteNumber(AiQuotaText.ReadNumber(total, "amount")) is not double amount)
            {
                continue;
            }

            AddWindow(windows, new QuotaWindow
            {
                Label = label,
                RemainingAmount = amount,
                Unit = AiQuotaText.ReadString(total, "currency"),
            });
        }
    }

    /// <summary>把 amount / cost 接口的时段统计转成窗口；指标名直接取接口字段名，不翻译。</summary>
    /// <param name="amountBiz">请求与 Token 统计的业务数据。</param>
    /// <param name="costBiz">消费统计的业务数据。</param>
    /// <param name="windows">目标窗口列表。</param>
    private static void AppendUsageWindows(
        JsonElement amountBiz,
        JsonElement costBiz,
        List<QuotaWindow> windows)
    {
        string period = DescribePeriod(amountBiz);
        var counters = new Dictionary<string, double>(StringComparer.Ordinal);

        if (AiQuotaText.TryGetProperty(amountBiz, "series", out JsonElement series)
            && series.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in series.EnumerateArray())
            {
                AccumulateUsage(item, "buckets", "usage", counters);
            }
        }

        foreach ((string name, double value) in counters.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            AddWindow(windows, new QuotaWindow
            {
                Label = PeriodLabel(period, name),
                RemainingAmount = value,
                Unit = UnitForCounter(name),
            });
        }

        if (AiQuotaText.TryGetProperty(amountBiz, "function_series", out JsonElement functions)
            && functions.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement function in functions.EnumerateArray())
            {
                if (function.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var functionCounters = new Dictionary<string, double>(StringComparer.Ordinal);
                AccumulateUsage(function, "buckets", "usage", functionCounters);
                string unit = AiQuotaText.ReadString(function, "unit");

                foreach ((string name, double value) in functionCounters.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    AddWindow(windows, new QuotaWindow
                    {
                        Group = AiQuotaText.ReadString(function, "model"),
                        Label = PeriodLabel(period, name),
                        RemainingAmount = value,
                        Unit = unit,
                    });
                }
            }
        }

        if (AiQuotaText.TryGetProperty(costBiz, "data", out JsonElement costGroups)
            && costGroups.ValueKind == JsonValueKind.Array)
        {
            var costs = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (JsonElement group in costGroups.EnumerateArray())
            {
                if (group.ValueKind != JsonValueKind.Object
                    || !AiQuotaText.TryGetProperty(group, "series", out JsonElement costSeries)
                    || costSeries.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                string currency = AiQuotaText.ReadString(group, "currency");
                foreach (JsonElement item in costSeries.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object
                        || !AiQuotaText.TryGetProperty(item, "buckets", out JsonElement buckets)
                        || buckets.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (JsonElement bucket in buckets.EnumerateArray())
                    {
                        double? value = ReadFiniteNumber(AiQuotaText.ReadNumber(bucket, "cost"));
                        if (value is double number)
                        {
                            costs[currency] = costs.GetValueOrDefault(currency) + number;
                        }
                    }
                }
            }

            foreach ((string currency, double value) in costs.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                AddWindow(windows, new QuotaWindow
                {
                    Label = PeriodLabel(period, "消费金额"),
                    RemainingAmount = value,
                    Unit = currency,
                });
            }
        }
    }

    /// <summary>拼接时段与指标名；接口没给时段时不留下前导空格。</summary>
    /// <param name="period">时段标签，可能为空。</param>
    /// <param name="name">接口字段名或中文指标名。</param>
    private static string PeriodLabel(string period, string name)
        => period.Length > 0 ? $"{period} {name}" : name;

    /// <summary>按接口自带的 start / end 生成时段标签，接口没给时间时返回空串。</summary>
    /// <param name="amountBiz">请求与 Token 统计的业务数据。</param>
    private static string DescribePeriod(JsonElement amountBiz)
    {
        double? start = AiQuotaText.ReadNumber(amountBiz, "start");
        double? end = AiQuotaText.ReadNumber(amountBiz, "end");
        if (start is not double from || end is not double to || to <= from)
        {
            return string.Empty;
        }

        double days = Math.Round((to - from) / OneDay.TotalSeconds);
        if (days <= 1.0)
        {
            return "今天";
        }

        return $"近 {days:0} 天";
    }

    /// <summary>累加一组 buckets 里的用量字段，字段名沿用接口原文。</summary>
    /// <param name="item">series / function_series 的单项。</param>
    /// <param name="bucketsField">桶数组字段名。</param>
    /// <param name="usageField">用量对象字段名。</param>
    /// <param name="totals">累加结果。</param>
    private static void AccumulateUsage(
        JsonElement item,
        string bucketsField,
        string usageField,
        Dictionary<string, double> totals)
    {
        if (item.ValueKind != JsonValueKind.Object
            || !AiQuotaText.TryGetProperty(item, bucketsField, out JsonElement buckets)
            || buckets.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement bucket in buckets.EnumerateArray())
        {
            if (bucket.ValueKind != JsonValueKind.Object
                || !AiQuotaText.TryGetProperty(bucket, usageField, out JsonElement usage)
                || usage.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (JsonProperty counter in usage.EnumerateObject())
            {
                if (ReadFiniteNumber(AiQuotaText.ReadNumber(usage, counter.Name)) is double value)
                {
                    totals[counter.Name] = totals.GetValueOrDefault(counter.Name) + value;
                }
            }
        }
    }

    /// <summary>按接口字段名给出展示单位，未知字段不带单位。</summary>
    private static string UnitForCounter(string name)
        => string.Equals(name, "REQUEST", StringComparison.OrdinalIgnoreCase)
            ? "次"
            : name.Contains("TOKEN", StringComparison.OrdinalIgnoreCase) ? "Tokens" : string.Empty;

    /// <summary>只接受有限数值，避免把 NaN / Infinity 写进快照。</summary>
    private static double? ReadFiniteNumber(double? value)
        => value is double number && double.IsFinite(number) ? number : null;

    /// <summary>加入窗口，超过上限后不再追加。</summary>
    private static void AddWindow(List<QuotaWindow> windows, QuotaWindow window)
    {
        if (windows.Count < MaxWindowCount)
        {
            windows.Add(window);
        }
    }

    private static AiQuotaSnapshot NewSnapshot(DateTimeOffset fetchedAt) => new()
    {
        Provider = AiQuotaProviderKind.DeepSeekWeb,
        DisplayName = "DeepSeek",
        FetchedAt = fetchedAt,
    };

    /// <summary>浏览器不可用或没读到页面时的简短原因；页面缺失由「添加账号」弹窗自动打开。</summary>
    private static AiQuotaSnapshot Guidance(AiQuotaFetchContext context, DateTimeOffset now)
    {
        string reason = context.CdpUnavailableReason.Length > 0
            ? context.CdpUnavailableReason
            : "没有读到 DeepSeek 页面会话，请确认浏览器里已登录该账号。";

        return Failure(now, reason);
    }

    /// <summary>构造失败快照。</summary>
    private static AiQuotaSnapshot Failure(DateTimeOffset now, string message)
        => Fail(NewSnapshot(now), message);

    /// <summary>把快照标记为失败。</summary>
    private static AiQuotaSnapshot Fail(AiQuotaSnapshot snapshot, string message)
    {
        snapshot.Succeeded = false;
        snapshot.ErrorMessage = message;
        snapshot.Windows = [];
        return snapshot;
    }

    /// <summary>把异常翻译成中文原因。</summary>
    private static string DescribeFailure(Exception exception) => exception switch
    {
        CdpProtocolException => "与浏览器的调试连接已中断，请确认浏览器仍在运行后重试。",
        TimeoutException => "读取 DeepSeek 额度超时，请稍后重试。",
        HttpRequestException => "访问 DeepSeek 额度接口失败，请检查网络后重试。",
        _ => "读取 DeepSeek 额度时出现异常，请稍后重试。",
    };
}
