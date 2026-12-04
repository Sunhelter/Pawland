using System.Globalization;
using System.Net;
using System.Text.Json;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Google Stitch 网页额度源（ADR-0008）：只保留 Wiz <c>batchexecute</c> 响应的纯函数解析与协议常量。
/// </summary>
/// <remarks>
/// <para>数据由篡改猴脚本在浏览器内请求设置页背后的 <c>batchexecute</c> 接口，再把原始正文与状态码推来；
/// 应用不持令牌、不连浏览器、不发任何外部请求。Stitch 与 Gemini / Antigravity 共享同一套
/// <c>.google.com</c> 登录态，脚本侧只需要额外的 Wiz XSRF 令牌（<c>SNlM0e</c>）。</para>
/// <para>响应是「<c>)]}'</c> 防劫持前缀 + 若干「长度数字 + JSON 分片」」的 Wiz 私有格式，
/// 目标数据藏在 <c>wrb.fr</c> / <see cref="RpcId"/> 条目的内层 JSON 数组里：索引 8 为今日已用积分，
/// 索引 9 为每日上限。解析全部拆成静态纯函数，离线单测直接用联调得到的脱敏样本。</para>
/// </remarks>
public sealed class StitchWebQuotaProvider : IAiQuotaProvider
{
    /// <summary>设置页地址，也是引导用户回浏览器登录时的入口。</summary>
    public const string SettingsPageUrl = "https://stitch.google.com/settings";

    /// <summary>设置页背后的 Wiz 批量执行端点；<c>rpcids</c> 与 <see cref="RpcId"/> 必须一致。</summary>
    public const string BatchExecuteUrl =
        "https://stitch.google.com/_/Nemo/data/batchexecute?rpcids=N5xENe&source-path=%2Fsettings&rt=c";

    /// <summary>读取每日积分的 RPC 标识。</summary>
    public const string RpcId = "N5xENe";

    /// <summary>窗口标签，也是设置页与灵动岛上的展示名。</summary>
    public const string DailyCreditsLabel = "今日积分";

    /// <summary>额度单位。</summary>
    public const string CreditsUnit = "积分";

    /// <summary>Wiz 响应里的 RPC 结果标记。</summary>
    private const string RpcResultMarker = "wrb.fr";

    /// <summary>Wiz 响应体开头的防劫持前缀。</summary>
    private const string AntiHijackPrefix = ")]}'";

    /// <summary>内层数组里「今日已用积分」的下标。</summary>
    private const int UsedIndex = 8;

    /// <summary>内层数组里「每日上限」的下标。</summary>
    private const int TotalIndex = 9;

    /// <summary>分片里嵌套数组的最大穿透层数，防止异常响应把扫描拖成深递归。</summary>
    private const int MaxChunkDepth = 3;

    /// <summary>单行内的最大尝试次数：命中目标分片就返回，畸形行不会无限重试。</summary>
    private const int MaxLineAttempts = 64;

    /// <summary>整段正文兜底扫描的最大尝试次数，覆盖「多行格式化但只有一个数组」的写法。</summary>
    private const int MaxBodyAttempts = 256;

    /// <summary>登录态失效的统一引导：回浏览器重新登录 Stitch 设置页。</summary>
    private const string ExpiredMessage = "Stitch 网页登录已失效，请在浏览器中重新登录 stitch.google.com 后重新同步。";

    /// <summary>RPC 明确报错（未开通 Stitch / 无权限）时的提示。</summary>
    private const string NotEnabledMessage =
        "Stitch 未向该 Google 账号返回额度数据，请确认该账号已访问并开通 stitch.google.com 后重新同步。";

    /// <summary>响应结构不可解析（页面或接口改版）时的提示。</summary>
    private const string StructureMessage =
        "Stitch 额度接口返回的数据结构无法识别，页面可能已改版，请稍后重试。";

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.StitchWeb;

    /// <inheritdoc />
    public string DisplayName => "Stitch";

    /// <summary>
    /// 把一次 <c>batchexecute</c> 的原始响应解析成快照。
    /// </summary>
    /// <param name="body">响应正文，可以为 <see langword="null"/>。</param>
    /// <param name="statusCode">HTTP 状态码，脚本按真实响应填入。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>
    /// 有可用数据时为只含一个「今日积分」窗口的成功快照；状态码异常、登录页 HTML、
    /// 未开通 Stitch 或结构不可解析时为带中文原因与空窗口列表的失败快照。
    /// </returns>
    /// <remarks>任何情况下都不抛异常：单源故障只影响这一张卡片。</remarks>
    public static AiQuotaSnapshot ParseBatchExecuteResponse(
        string? body,
        HttpStatusCode statusCode,
        DateTimeOffset fetchedAt)
    {
        AiQuotaSnapshot snapshot = NewSnapshot(fetchedAt);

        string? httpFailure = DescribeHttpFailure(statusCode);
        if (httpFailure is not null)
        {
            return Fail(snapshot, httpFailure);
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return Fail(snapshot, "Stitch 额度接口没有返回内容，请稍后重试。");
        }

        string text = body.Trim();

        // 未登录时 services 会直接回登录页 HTML，而不是 401。
        if (text.StartsWith('<'))
        {
            return Fail(snapshot, ExpiredMessage);
        }

        if (text.StartsWith(AntiHijackPrefix, StringComparison.Ordinal))
        {
            text = text[AntiHijackPrefix.Length..];
        }

        StitchCredits credits = FindCredits(text);

        if (!credits.Found)
        {
            // 只有「没解析出额度」时才把 Google 账号域名当成登录页的旁证：
            // 正常分片里偶尔也会出现这个域名，提前判定会把有效数据误判成登录失效。
            return Fail(snapshot, LooksLikeLoginPage(text) ? ExpiredMessage : StructureMessage);
        }

        if (credits.Failure is string failure)
        {
            return Fail(snapshot, failure);
        }

        double total = credits.Limit;
        double used = credits.Used;
        double remainingPercent = Math.Clamp((total - used) / total * 100.0, 0.0, 100.0);

        snapshot.Windows =
        [
            new QuotaWindow
            {
                Label = DailyCreditsLabel,
                RemainingPercent = remainingPercent,
                UsedAmount = used,
                TotalAmount = total,
                RemainingAmount = Math.Max(0.0, total - used),
                Unit = CreditsUnit,
            },
        ];

        return snapshot;
    }

    /// <summary>把 HTTP 状态码翻译成失败原因；2xx 返回 <see langword="null"/> 表示可以继续解析。</summary>
    /// <param name="statusCode">HTTP 状态码。</param>
    private static string? DescribeHttpFailure(HttpStatusCode statusCode)
    {
        int code = (int)statusCode;

        if (code is 401 or 403)
        {
            return ExpiredMessage;
        }

        if (code == 429)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Stitch 额度接口返回 HTTP {code}，请求过于频繁，请稍后重试。");
        }

        return code is < 200 or >= 300
            ? string.Create(CultureInfo.InvariantCulture, $"Stitch 额度接口返回 HTTP {code}，请稍后重试。")
            : null;
    }

    /// <summary>
    /// 在整段响应里找出 <c>wrb.fr</c> / <see cref="RpcId"/> 条目并读出今日积分。
    /// </summary>
    /// <param name="text">已剥离防劫持前缀的正文。</param>
    /// <remarks>先按行找（Wiz 的常见形态是一行长度数字、一行 JSON 分片），找不到再整段兜底扫描。</remarks>
    private static StitchCredits FindCredits(string text)
    {
        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.Trim();

            if (line.Length == 0 || IsLengthMarker(line))
            {
                continue;
            }

            StitchCredits found = FindInFragment(line, MaxLineAttempts);
            if (found.Found)
            {
                return found;
            }
        }

        return FindInFragment(text, MaxBodyAttempts);
    }

    /// <summary>
    /// 在一段文本里按 '[' 逐个尝试截出配平的 JSON 数组，直到命中目标条目。
    /// </summary>
    /// <param name="fragment">待扫描的文本。</param>
    /// <param name="maxAttempts">最多尝试的起始位置数量，避免畸形正文把扫描拖长。</param>
    private static StitchCredits FindInFragment(string fragment, int maxAttempts)
    {
        int index = 0;
        int attempts = 0;

        while (index < fragment.Length && attempts < maxAttempts)
        {
            int start = fragment.IndexOf('[', index);
            if (start < 0)
            {
                break;
            }

            attempts++;

            if (TrySliceArray(fragment, start, out string slice))
            {
                try
                {
                    using JsonDocument document = JsonDocument.Parse(slice);
                    StitchCredits found = FindEntries(document.RootElement, 0);
                    if (found.Found)
                    {
                        return found;
                    }

                    // 整个数组已经解析过且不含目标条目：直接跳过它，
                    // 否则会为内部每个 '[' 重复切片解析，大分片下白白耗尽尝试次数。
                    index = start + slice.Length;
                    continue;
                }
                catch (JsonException)
                {
                    // 这一段不是合法 JSON（例如被截断），继续往后找下一个起点。
                }
            }

            index = start + 1;
        }

        return default;
    }

    /// <summary>判断一段没有解析出额度的正文是否更像 Google 登录页。</summary>
    /// <param name="text">已剥离防劫持前缀的正文。</param>
    private static bool LooksLikeLoginPage(string text)
        => text.Contains("accounts.google.com", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 从 <paramref name="start"/> 处的 '[' 起截出一段括号配平的数组文本；字符串内的括号不计数。
    /// </summary>
    /// <param name="text">源文本。</param>
    /// <param name="start">起始位置，必须是 '['。</param>
    /// <param name="slice">截出的数组文本。</param>
    /// <returns>找到配平的结尾时为 <see langword="true"/>；正文被截断时为 <see langword="false"/>。</returns>
    private static bool TrySliceArray(string text, int start, out string slice)
    {
        slice = string.Empty;

        if (start < 0 || start >= text.Length || text[start] != '[')
        {
            return false;
        }

        int depth = 0;
        bool inString = false;
        bool escaped = false;

        for (int index = start; index < text.Length; index++)
        {
            char current = text[index];

            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (current == '\\')
                {
                    escaped = true;
                }
                else if (current == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (current)
            {
                case '"':
                    inString = true;
                    break;
                case '[':
                    depth++;
                    break;
                case ']':
                    depth--;
                    if (depth == 0)
                    {
                        slice = text[start..(index + 1)];
                        return true;
                    }

                    break;
                default:
                    break;
            }
        }

        return false;
    }

    /// <summary>
    /// 在一个已解析的数组里找 <c>["wrb.fr", "N5xENe", …]</c> 条目，允许分片外面再包一层数组。
    /// </summary>
    /// <param name="element">当前数组元素。</param>
    /// <param name="depth">已下钻的层数。</param>
    private static StitchCredits FindEntries(JsonElement element, int depth)
    {
        if (depth > MaxChunkDepth || element.ValueKind != JsonValueKind.Array)
        {
            return default;
        }

        if (element.GetArrayLength() >= 3
            && element[0].ValueKind == JsonValueKind.String
            && element[1].ValueKind == JsonValueKind.String)
        {
            // 形如 ["wrb.fr", "N5xENe", "<innerJson>", null, null, null, "generic"]。
            if (string.Equals(element[0].GetString(), RpcResultMarker, StringComparison.Ordinal)
                && string.Equals(element[1].GetString(), RpcId, StringComparison.Ordinal))
            {
                return ReadRpcEntry(element);
            }

            // 其余条目（di / af.httprm 等）与额度无关，直接跳过。
            return default;
        }

        foreach (JsonElement child in element.EnumerateArray())
        {
            StitchCredits found = FindEntries(child, depth + 1);
            if (found.Found)
            {
                return found;
            }
        }

        return default;
    }

    /// <summary>
    /// 读取一条 <c>wrb.fr</c> 条目：载荷为 <see langword="null"/> 或带错误码都表示「未开通 / 无权限」。
    /// </summary>
    /// <param name="entry">形如 <c>[标记, RPC, 载荷, …]</c> 的数组。</param>
    private static StitchCredits ReadRpcEntry(JsonElement entry)
    {
        // 第 6 个元素是 Wiz 的错误码数组（例如 [3]），与空载荷一样按「该账号没开通」处理。
        bool hasErrorCode = entry.GetArrayLength() > 5
            && entry[5].ValueKind == JsonValueKind.Array
            && entry[5].GetArrayLength() > 0;

        if (hasErrorCode || entry[2].ValueKind != JsonValueKind.String)
        {
            return new StitchCredits(true, 0.0, 0.0, NotEnabledMessage);
        }

        return ReadDailyCredits(entry[2].GetString());
    }

    /// <summary>解析内层 JSON 数组：索引 8 为今日已用积分，索引 9 为每日上限。</summary>
    /// <param name="payload">内层 JSON 文本，可以为 <see langword="null"/> 或空串。</param>
    private static StitchCredits ReadDailyCredits(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return new StitchCredits(true, 0.0, 0.0, StructureMessage);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(payload);
            JsonElement data = document.RootElement;

            // 真实样本是单层数组；个别版本会再包一层，剥一次即可。
            if (data.ValueKind == JsonValueKind.Array
                && data.GetArrayLength() == 1
                && data[0].ValueKind == JsonValueKind.Array)
            {
                data = data[0];
            }

            if (data.ValueKind != JsonValueKind.Array || data.GetArrayLength() <= TotalIndex)
            {
                return new StitchCredits(true, 0.0, 0.0, StructureMessage);
            }

            if (ReadCount(data[UsedIndex]) is not double used || ReadCount(data[TotalIndex]) is not double total)
            {
                return new StitchCredits(true, 0.0, 0.0, StructureMessage);
            }

            return used < 0.0 || total <= 0.0
                ? new StitchCredits(true, 0.0, 0.0, StructureMessage)
                : new StitchCredits(true, used, total, null);
        }
        catch (JsonException)
        {
            return new StitchCredits(true, 0.0, 0.0, StructureMessage);
        }
    }

    /// <summary>读取一个只可能是数字的计数项，数字与数字字符串都接受。</summary>
    /// <param name="value">数组里的原始元素。</param>
    /// <returns>有限数值；不是数字或不是有限数时为 <see langword="null"/>。</returns>
    private static double? ReadCount(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.TryGetDouble(out double number) && double.IsFinite(number) ? number : null;
        }

        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(
                value.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out double parsed)
            && double.IsFinite(parsed))
        {
            return parsed;
        }

        return null;
    }

    /// <summary>判断一行是否只是 Wiz 的长度标记（纯数字）。</summary>
    /// <param name="line">已去除首尾空白的行。</param>
    private static bool IsLengthMarker(string line)
    {
        foreach (char current in line)
        {
            if (!char.IsAsciiDigit(current))
            {
                return false;
            }
        }

        return line.Length > 0;
    }

    private static AiQuotaSnapshot NewSnapshot(DateTimeOffset fetchedAt) => new()
    {
        Provider = AiQuotaProviderKind.StitchWeb,
        DisplayName = "Stitch",
        FetchedAt = fetchedAt,
    };

    /// <summary>把快照标记为失败。</summary>
    /// <param name="snapshot">目标快照。</param>
    /// <param name="message">中文失败原因。</param>
    private static AiQuotaSnapshot Fail(AiQuotaSnapshot snapshot, string message)
    {
        snapshot.Succeeded = false;
        snapshot.ErrorMessage = message;
        snapshot.Windows = [];
        return snapshot;
    }

    /// <summary>一次解析的结论：是否命中目标条目、读到的已用与上限、以及失败原因。</summary>
    /// <param name="Found">是否找到 <c>wrb.fr</c> / <see cref="RpcId"/> 条目。</param>
    /// <param name="Used">今日已用积分。</param>
    /// <param name="Limit">每日积分上限。</param>
    /// <param name="Failure">命中条目但不可用时的中文原因。</param>
    private readonly record struct StitchCredits(bool Found, double Used, double Limit, string? Failure);
}
