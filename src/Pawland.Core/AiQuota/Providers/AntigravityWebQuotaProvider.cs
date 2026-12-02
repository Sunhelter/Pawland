using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// Antigravity Web 额度源（ADR-0007 变更记录）。该站点没有独立的额度地址，
/// 额度只出现在 <c>antigravity.google.com/remote</c> 页面「设置 → Models &amp; Usage」弹窗里，
/// 因此只能从已打开页面只读提取套餐名与各模型分组的周 / 5 小时剩余额度。
/// </summary>
/// <remarks>
/// <para>页面结构为「分组标题 + 若干额度行」，用 <see cref="QuotaTextLines"/> 的行扫描逻辑解析：
/// 分组标题行不带百分比，额度行的标签与百分比可能同行也可能分两行。</para>
/// <para>面板背后的只读接口目前没有确认到可离线复放的地址与认证方式，因此仍按「读页面」实现，
/// 并且只在用户显式点「刷新 / 连接」时连一次浏览器：后台定时刷新既不连 CDP 也不探测端口，
/// 界面上保留最近一次成功的快照与其更新时间。接口一旦确认可纯 HTTP 复放，再按 Gemini 的做法
/// 改成「一次取会话 + 后台静默 HTTP」。</para>
/// </remarks>
public sealed class AntigravityWebQuotaProvider : IAiQuotaProvider
{
    /// <summary>额度面板所在页面。</summary>
    public const string RemotePageUrl = "https://antigravity.google.com/remote";

    /// <summary>Edge 的远程调试开关页面。</summary>
    public const string RemoteDebuggingPage = "edge://inspect/#remote-debugging";

    /// <summary>
    /// 只读定位脚本：从页面里取出「Models &amp; Usage」面板的最小容器文本。
    /// </summary>
    /// <remarks>
    /// 整页 <c>innerText</c> 会混入对话正文（正文里也可能出现「Weekly Limit Remaining」这类字样），
    /// 因此这里按「同时含面板副标题、套餐行与额度行」的条件筛选，并对候选按文本长度升序取最小容器。
    /// </remarks>
    public const string PageTextScript =
        """
        (() => {
          const all = Array.from(document.querySelectorAll('body *'));
          const candidates = all.filter(el => {
            const t = el.innerText || '';
            return t.indexOf('Models & Usage') >= 0
              && t.indexOf('Your plan:') >= 0
              && t.indexOf('Weekly Limit Remaining') >= 0;
          });
          if (!candidates.length) { return { text: '' }; }
          candidates.sort((a, b) => (a.innerText || '').length - (b.innerText || '').length);
          return { text: candidates[0].innerText || '' };
        })()
        """;

    /// <summary>面板原文到额度窗口标签的映射；标签直接使用原文，不做翻译。</summary>
    private static readonly QuotaLabelRule[] LabelRules =
    [
        new("Weekly Limit Remaining", "Weekly Limit Remaining"),
        new("Five Hour Limit Remaining", "Five Hour Limit Remaining"),
    ];

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.AntigravityWeb;

    /// <inheritdoc />
    public string DisplayName => "Antigravity";

    /// <inheritdoc />
    /// <remarks>
    /// 额度只存在于页面弹窗文本里，没有可离线复用的接口；因此后台轮询不会把它排进队列
    /// （调度层据 <see cref="BrowserOnly"/> 跳过），避免每隔几分钟弹一次远程调试授权。
    /// </remarks>
    public bool BrowserOnly => true;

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

        // 后台静默刷新连一次浏览器都不该做：直接失败，让调度层保留上次成功快照与其更新时间。
        if (!context.AllowInteractiveBrowserConnect)
        {
            return Failure(
                now,
                "后台静默刷新不会连接浏览器，Antigravity 额度只在手动刷新时从页面读取，此处展示的是上次成功的数据。");
        }

        IChromiumCdpClient? client = await context.GetCdpAsync(cancellationToken).ConfigureAwait(false);
        if (client is null)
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
        foreach (string rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();

            // 面板把套餐写成「Your plan: <名称>」；升级建议里也会出现「Google AI Ultra」，
            // 所以只认这个前缀，避免把可升级的目标当成当前套餐。
            if (line.StartsWith("Your plan:", StringComparison.OrdinalIgnoreCase))
            {
                return line["Your plan:".Length..].Trim();
            }

            if (line.StartsWith("Your plan：", StringComparison.OrdinalIgnoreCase))
            {
                return line["Your plan：".Length..].Trim();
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
