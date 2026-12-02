using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Antigravity Web 额度源（ADR-0007）。该站点没有独立的额度地址，
/// 额度只出现在 <c>antigravity.google.com/remote</c> 页面「设置 → Models &amp; Usage」弹窗里，
/// 因此只能从已打开页面只读提取套餐名与各模型分组的周 / 5 小时剩余额度。
/// </summary>
/// <remarks>
/// 页面结构为「分组标题 + 若干额度行」，用 <see cref="QuotaTextLines"/> 的行扫描逻辑解析：
/// 分组标题行不带百分比，额度行的标签与百分比可能同行也可能分两行。
/// </remarks>
public sealed class AntigravityWebQuotaProvider : IAiQuotaProvider
{
    /// <summary>额度面板所在页面。</summary>
    public const string RemotePageUrl = "https://antigravity.google.com/remote";

    /// <summary>Edge 的远程调试开关页面。</summary>
    public const string RemoteDebuggingPage = "edge://inspect/#remote-debugging";

    /// <summary>读取页面文本的只读脚本。</summary>
    public const string PageTextScript =
        "(() => ({ text: document.body ? document.body.innerText : '' }))()";

    /// <summary>页面文案到额度窗口标签的映射，长的关键词排在前面。</summary>
    private static readonly QuotaLabelRule[] LabelRules =
    [
        new("five hour", "5 小时"),
        new("five-hour", "5 小时"),
        new("5 hour", "5 小时"),
        new("5 小时", "5 小时"),
        new("5小时", "5 小时"),
        new("weekly", "每周"),
        new("每周", "每周"),
        new("daily", "每天"),
        new("每天", "每天"),
    ];

    /// <summary>可能的套餐名，按具体到宽泛排列。</summary>
    private static readonly string[] KnownPlans = ["Google AI Ultra", "Google AI Pro", "Antigravity Pro"];

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.AntigravityWeb;

    /// <inheritdoc />
    public string DisplayName => "Antigravity";

    /// <summary>判断地址是否为 Antigravity 的 remote 页面。</summary>
    /// <param name="uri">页面地址。</param>
    /// <returns>命中 <c>antigravity.google.com/remote</c> 时为 <see langword="true"/>。</returns>
    public static bool IsRemotePage(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        return uri.IsAbsoluteUri
            && string.Equals(uri.Host, "antigravity.google.com", StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.AbsolutePath.TrimEnd('/'), "/remote", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>解析 Models &amp; Usage 面板文本。</summary>
    /// <param name="text">面板纯文本，可以为 <see langword="null"/>。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照；没有识别到分组额度时返回失败快照。</returns>
    public static AiQuotaSnapshot ParseUsagePanelText(string? text, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AntigravityWeb,
            DisplayName = "Antigravity",
            FetchedAt = fetchedAt,
        };

        if (string.IsNullOrWhiteSpace(text))
        {
            return Fail(snapshot, "没有读取到 Antigravity 页面内容，请确认页面已打开并展开 Models & Usage 面板。");
        }

        List<QuotaWindow> windows = QuotaTextLines.Collect(text, LabelRules, DetectGroup, fetchedAt);
        if (windows.Count == 0)
        {
            return Fail(
                snapshot,
                $"未能从 Antigravity 页面识别到额度信息，请打开 {RemotePageUrl} 的「设置 → Models & Usage」面板后重试。");
        }

        snapshot.PlanName = DetectPlan(text);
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

        if (context.Cdp is not IChromiumCdpClient client)
        {
            return Guidance(context, now);
        }

        try
        {
            IReadOnlyList<ChromiumTargetInfo> targets = await client
                .GetTargetsAsync(cancellationToken)
                .ConfigureAwait(false);

            ChromiumTargetInfo? target = CdpPageFinder.FindPage(targets, IsRemotePage);
            if (target is null)
            {
                return Failure(
                    now,
                    $"未找到已打开的 Antigravity 页面。请在浏览器中打开 {RemotePageUrl}，展开「设置 → Models & Usage」面板后重试。");
            }

            IChromiumCdpSession session = await client
                .AttachToTargetAsync(target.TargetId, cancellationToken)
                .ConfigureAwait(false);

            try
            {
                ChromiumEvaluationResult evaluation = await client
                    .EvaluateAsync(session, PageTextScript, cancellationToken)
                    .ConfigureAwait(false);

                if (!evaluation.Succeeded)
                {
                    return Failure(now, "Antigravity 页面脚本执行失败，请刷新页面后重试。");
                }

                return ParseUsagePanelText(ReadPageText(evaluation.ValueJson), now);
            }
            finally
            {
                await CdpSessionCleanup.DetachQuietlyAsync(client, session).ConfigureAwait(false);
            }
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

    /// <summary>识别分组标题行。</summary>
    /// <param name="line">文本行（调用方已保证不含百分比）。</param>
    /// <returns>分组名；不是分组标题时为 <see langword="null"/>。</returns>
    private static string? DetectGroup(string line)
    {
        if (line.Contains("Gemini Models", StringComparison.OrdinalIgnoreCase)
            || line.Contains("Gemini 模型", StringComparison.OrdinalIgnoreCase))
        {
            return "Gemini Models";
        }

        if (line.Contains("Claude", StringComparison.OrdinalIgnoreCase)
            || line.Contains("GPT", StringComparison.OrdinalIgnoreCase))
        {
            return "Claude and GPT models";
        }

        return null;
    }

    /// <summary>从页面文本识别套餐名。</summary>
    /// <param name="text">页面纯文本。</param>
    private static string DetectPlan(string text)
    {
        foreach (string plan in KnownPlans)
        {
            if (text.Contains(plan, StringComparison.OrdinalIgnoreCase))
            {
                return plan;
            }
        }

        return string.Empty;
    }

    /// <summary>从脚本返回值里读页面文本。</summary>
    /// <param name="valueJson">脚本返回值的 JSON 文本。</param>
    private static string ReadPageText(string? valueJson)
    {
        if (string.IsNullOrWhiteSpace(valueJson))
        {
            return string.Empty;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(valueJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? AiQuotaText.ReadString(document.RootElement, "text")
                : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    /// <summary>生成浏览器不可用时的中文引导。</summary>
    /// <param name="context">采集上下文。</param>
    /// <param name="now">当前时刻。</param>
    private static AiQuotaSnapshot Guidance(AiQuotaFetchContext context, DateTimeOffset now)
    {
        string reason = context.CdpUnavailableReason.Length > 0
            ? context.CdpUnavailableReason
            : "未连接到浏览器。";

        return Failure(
            now,
            $"{reason}请在浏览器中打开 {RemotePageUrl} 并展开 Models & Usage 面板，"
            + $"同时确认已在 {RemoteDebuggingPage} 开启远程调试后重试。");
    }

    /// <summary>构造失败快照。</summary>
    /// <param name="now">快照时刻。</param>
    /// <param name="message">中文原因。</param>
    private static AiQuotaSnapshot Failure(DateTimeOffset now, string message) => Fail(
        new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AntigravityWeb,
            DisplayName = "Antigravity",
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
        TimeoutException => "读取 Antigravity 额度超时，请稍后重试。",
        _ => "读取 Antigravity 额度时出现异常，请稍后重试。",
    };
}
