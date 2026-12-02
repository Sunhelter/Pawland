using System.Text.Json;
using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota.Providers;

/// <summary>
/// OpenCode Go 额度源（ADR-0007）。只从已打开的控制台页读取，不硬编码任何组织 ID：
/// 默认按 <c>https://opencode.ai/console/&lt;组织&gt;/go</c> 动态匹配，
/// 用户在设置里填了控制台地址时改为精确匹配那一个页面。
/// </summary>
/// <remarks>
/// <para>优先解析页面内嵌的结构化状态（<c>rolling</c> / <c>weekly</c> / <c>monthly</c> 三项的
/// 剩余百分比与 <c>resetsAt</c>），解析不到再退回页面文案。</para>
/// <para>该站点没有可离线复用的会话接口，因此不保存任何凭据。</para>
/// </remarks>
public sealed class OpenCodeGoQuotaProvider : IAiQuotaProvider
{
    /// <summary>控制台首页，出现在引导文案里。</summary>
    public const string ConsoleUrl = "https://opencode.ai/console";

    /// <summary>Edge 的远程调试开关页面。</summary>
    public const string RemoteDebuggingPage = "edge://inspect/#remote-debugging";

    /// <summary>读取结构化状态与页面文本的只读脚本。</summary>
    public const string PageStateScript =
        "(() => { const node = document.getElementById('__NEXT_DATA__');"
        + " const state = node && node.textContent ? node.textContent.slice(0, 200000) : '';"
        + " return { state: state, text: document.body ? document.body.innerText : '' }; })()";

    /// <summary>结构里的周期字段名。</summary>
    private static readonly string[] CycleNames = ["rolling", "weekly", "monthly"];

    /// <summary>明确的百分比字段名。</summary>
    private static readonly string[] PercentNames =
    [
        "remainingPercent",
        "remaining_percent",
        "percentRemaining",
        "percent_remaining",
        "remainingRatio",
        "remaining_ratio",
        "percentage",
        "percent",
    ];

    /// <summary>可能表示剩余量、需要按「不超过 100 才当百分比」处理的字段名。</summary>
    private static readonly string[] FallbackPercentNames = ["remaining", "left", "available"];

    /// <summary>可能的「已用」字段名。</summary>
    private static readonly string[] UsedNames = ["usedPercent", "used_percent", "percentUsed", "usedRatio", "used"];

    /// <summary>页面文案到窗口标签的映射。</summary>
    private static readonly QuotaLabelRule[] LabelRules =
    [
        new("rolling", "滚动额度"),
        new("滚动", "滚动额度"),
        new("weekly", "每周"),
        new("每周", "每周"),
        new("monthly", "每月"),
        new("每月", "每月"),
    ];

    /// <inheritdoc />
    public AiQuotaProviderKind Kind => AiQuotaProviderKind.OpenCodeGo;

    /// <inheritdoc />
    public string DisplayName => "OpenCode Go";

    /// <summary>判断地址是否为 OpenCode Go 控制台页（组织段任意，不写死）。</summary>
    /// <param name="uri">页面地址。</param>
    /// <returns>命中 <c>/console/&lt;组织&gt;/go</c> 时为 <see langword="true"/>。</returns>
    public static bool IsGoConsolePage(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);

        if (!uri.IsAbsoluteUri
            || (!string.Equals(uri.Host, "opencode.ai", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(uri.Host, "www.opencode.ai", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        string[] segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        return segments.Length == 3
            && string.Equals(segments[0], "console", StringComparison.OrdinalIgnoreCase)
            && segments[1].Length > 0
            && string.Equals(segments[2], "go", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>按配置判断某个页面是否为目标控制台页。</summary>
    /// <param name="uri">页面地址。</param>
    /// <param name="settings">AI 额度配置；<see cref="AiQuotaSettings.OpenCodeConsoleUrl"/> 非空时优先精确匹配。</param>
    /// <returns>命中时为 <see langword="true"/>。</returns>
    public static bool MatchesConsolePage(Uri uri, AiQuotaSettings settings)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(settings);

        if (!string.IsNullOrWhiteSpace(settings.OpenCodeConsoleUrl)
            && Uri.TryCreate(settings.OpenCodeConsoleUrl, UriKind.Absolute, out Uri? configured))
        {
            return IsSamePage(uri, configured);
        }

        return IsGoConsolePage(uri);
    }

    /// <summary>解析页面内嵌的结构化状态。</summary>
    /// <param name="json">状态 JSON，可以为 <see langword="null"/>。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照；没有可识别的周期数据时返回失败快照。</returns>
    public static AiQuotaSnapshot ParseStateJson(string? json, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            DisplayName = "OpenCode Go",
            FetchedAt = fetchedAt,
        };

        if (string.IsNullOrWhiteSpace(json))
        {
            return Fail(snapshot, "OpenCode Go 页面没有返回结构化状态。");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return Fail(snapshot, "OpenCode Go 页面状态不是合法 JSON。");
        }

        using (document)
        {
            var windows = new List<QuotaWindow>();
            CollectWindows(document.RootElement, windows, fetchedAt, depth: 0);

            if (windows.Count == 0)
            {
                return Fail(snapshot, "OpenCode Go 页面状态里没有找到滚动 / 每周 / 每月额度。");
            }

            snapshot.Windows = windows;
            snapshot.PlanName = AiQuotaText.ReadString(document.RootElement, "plan", "planName", "plan_name");
            return snapshot;
        }
    }

    /// <summary>解析控制台页面文案，作为结构化状态缺失时的兜底。</summary>
    /// <param name="text">页面纯文本，可以为 <see langword="null"/>。</param>
    /// <param name="fetchedAt">快照时刻。</param>
    /// <returns>快照；没有识别到周期额度时返回失败快照。</returns>
    public static AiQuotaSnapshot ParsePageText(string? text, DateTimeOffset fetchedAt)
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            DisplayName = "OpenCode Go",
            FetchedAt = fetchedAt,
        };

        List<QuotaWindow> windows = QuotaTextLines.Collect(text, LabelRules, groupSelector: null, fetchedAt);
        if (windows.Count == 0)
        {
            return Fail(
                snapshot,
                $"未能从 OpenCode Go 控制台识别到额度信息，请确认页面已加载（{ConsoleUrl}）后重试。");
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

        if (context.Cdp is not IChromiumCdpClient client)
        {
            return Guidance(context, now);
        }

        try
        {
            IReadOnlyList<ChromiumTargetInfo> targets = await client
                .GetTargetsAsync(cancellationToken)
                .ConfigureAwait(false);

            ChromiumTargetInfo? target = CdpPageFinder.FindPage(
                targets,
                page => MatchesConsolePage(page, context.Settings));

            if (target is null)
            {
                return Failure(now, BuildMissingPageMessage(context.Settings));
            }

            IChromiumCdpSession session = await client
                .AttachToTargetAsync(target.TargetId, cancellationToken)
                .ConfigureAwait(false);

            try
            {
                ChromiumEvaluationResult evaluation = await client
                    .EvaluateAsync(session, PageStateScript, cancellationToken)
                    .ConfigureAwait(false);

                if (!evaluation.Succeeded)
                {
                    return Failure(now, "OpenCode Go 控制台脚本执行失败，请刷新页面后重试。");
                }

                (string state, string text) = ReadPagePayload(evaluation.ValueJson);

                AiQuotaSnapshot snapshot = ParseStateJson(state, now);
                if (!snapshot.Succeeded)
                {
                    snapshot = ParsePageText(text, now);
                }

                return snapshot;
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

    /// <summary>递归扫描状态里的周期对象，转成额度窗口。</summary>
    /// <param name="element">当前节点。</param>
    /// <param name="windows">目标窗口列表。</param>
    /// <param name="now">当前时刻。</param>
    /// <param name="depth">当前递归深度，用于防御异常深的结构。</param>
    private static void CollectWindows(JsonElement element, List<QuotaWindow> windows, DateTimeOffset now, int depth)
    {
        if (depth > 8)
        {
            return;
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray())
                {
                    CollectWindows(item, windows, now, depth + 1);
                }

                return;

            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (IsCycleName(property.Name) && property.Value.ValueKind == JsonValueKind.Object)
                    {
                        QuotaWindow? window = BuildWindow(property.Name, property.Value, now);
                        if (window is not null && !HasWindow(windows, window.Label))
                        {
                            windows.Add(window);
                        }

                        CollectWindows(property.Value, windows, now, depth + 1);
                        continue;
                    }

                    if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        CollectWindows(property.Value, windows, now, depth + 1);
                    }
                }

                return;

            default:
                return;
        }
    }

    /// <summary>把一个周期对象转成额度窗口。</summary>
    /// <param name="cycleName">周期字段名。</param>
    /// <param name="cycle">周期对象。</param>
    /// <param name="now">当前时刻。</param>
    /// <returns>窗口；没有可用的百分比与重置信息时为 <see langword="null"/>。</returns>
    private static QuotaWindow? BuildWindow(string cycleName, JsonElement cycle, DateTimeOffset now)
    {
        double? percent = AiQuotaText.ReadNumber(cycle, PercentNames);

        if (percent is double explicitPercent)
        {
            percent = AiQuotaText.FromRatioOrPercent(explicitPercent);
        }
        else
        {
            // 兜底字段既可能是百分比也可能是次数，只在明显落在 0 到 100 时才当百分比。
            double? fallback = AiQuotaText.ReadNumber(cycle, FallbackPercentNames);
            if (fallback is double fallbackValue && fallbackValue >= 0 && fallbackValue <= 100)
            {
                percent = AiQuotaText.FromRatioOrPercent(fallbackValue);
            }

            if (percent is null)
            {
                double? used = AiQuotaText.ReadNumber(cycle, UsedNames);
                if (used is double usedValue && double.IsFinite(usedValue))
                {
                    percent = 100.0 - Math.Clamp(usedValue, 0.0, 100.0);
                }
            }
        }

        DateTimeOffset? resetsAt = AiQuotaText.ReadTimestamp(cycle, "resetsAt", "resets_at", "resetAt", "reset_at", "resetTime");
        string resetInText = AiQuotaText.ReadString(cycle, "resetsIn", "resets_in", "resetIn", "resetInText");

        if (resetsAt is null && resetInText.Length > 0)
        {
            resetsAt = AiQuotaText.TryParseResetAt(resetInText, now);
        }

        if (percent is null && resetsAt is null)
        {
            return null;
        }

        return new QuotaWindow
        {
            Label = MapCycleLabel(cycleName),
            RemainingPercent = AiQuotaText.ClampPercent(percent),
            ResetsAt = resetsAt,
            ResetInText = resetInText,
        };
    }

    /// <summary>判断字段名是否为一个周期。</summary>
    /// <param name="name">字段名。</param>
    private static bool IsCycleName(string name)
    {
        foreach (string cycle in CycleNames)
        {
            if (string.Equals(name, cycle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>把周期字段名映射成中文标签。</summary>
    /// <param name="name">周期字段名。</param>
    private static string MapCycleLabel(string name) => name.ToLowerInvariant() switch
    {
        "rolling" => "滚动额度",
        "weekly" => "每周",
        "monthly" => "每月",
        _ => name,
    };

    /// <summary>判断窗口是否已存在（同名周期只取第一个）。</summary>
    /// <param name="windows">已有窗口。</param>
    /// <param name="label">待检查的标签。</param>
    private static bool HasWindow(List<QuotaWindow> windows, string label)
    {
        foreach (QuotaWindow window in windows)
        {
            if (string.Equals(window.Label, label, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>从脚本返回值里读状态与页面文本。</summary>
    /// <param name="valueJson">脚本返回值的 JSON 文本。</param>
    private static (string State, string Text) ReadPagePayload(string? valueJson)
    {
        if (string.IsNullOrWhiteSpace(valueJson))
        {
            return (string.Empty, string.Empty);
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(valueJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return (string.Empty, string.Empty);
            }

            return (
                AiQuotaText.ReadString(document.RootElement, "state"),
                AiQuotaText.ReadString(document.RootElement, "text"));
        }
        catch (JsonException)
        {
            return (string.Empty, string.Empty);
        }
    }

    /// <summary>判断两个地址是否指向同一个控制台页（忽略协议、查询串与末尾斜杠）。</summary>
    /// <param name="page">页面地址。</param>
    /// <param name="configured">设置里填写的地址。</param>
    private static bool IsSamePage(Uri page, Uri configured)
        => string.Equals(page.Host, configured.Host, StringComparison.OrdinalIgnoreCase)
            && string.Equals(
                page.AbsolutePath.TrimEnd('/'),
                configured.AbsolutePath.TrimEnd('/'),
                StringComparison.OrdinalIgnoreCase);

    /// <summary>生成「没找到页面」的中文提示。</summary>
    /// <param name="settings">AI 额度配置。</param>
    private static string BuildMissingPageMessage(AiQuotaSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.OpenCodeConsoleUrl))
        {
            return $"未找到已打开的控制台页面 {settings.OpenCodeConsoleUrl}，请打开该页面后重试，或清空设置中的自定义地址改用自动匹配。";
        }

        return $"未找到已打开的 OpenCode Go 控制台页面（形如 {ConsoleUrl}/<组织>/go），请打开后重试；也可在设置中填写自己的控制台地址。";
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
            $"{reason}请在浏览器中打开 OpenCode Go 控制台，并在 {RemoteDebuggingPage} 开启远程调试后重试。");
    }

    /// <summary>构造失败快照。</summary>
    /// <param name="now">快照时刻。</param>
    /// <param name="message">中文原因。</param>
    private static AiQuotaSnapshot Failure(DateTimeOffset now, string message) => Fail(
        new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            DisplayName = "OpenCode Go",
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
        TimeoutException => "读取 OpenCode Go 额度超时，请稍后重试。",
        _ => "读取 OpenCode Go 额度时出现异常，请稍后重试。",
    };
}
