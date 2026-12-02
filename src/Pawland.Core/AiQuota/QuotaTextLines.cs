using Pawland.Core.Capsules;

namespace Pawland.Core.AiQuota;

/// <summary>把页面文案里的关键词映射成额度窗口标签。</summary>
/// <param name="Keyword">页面上的关键词，忽略大小写做包含匹配。</param>
/// <param name="Label">展示用的中文标签，例如「每周」「5 小时」。</param>
internal sealed record QuotaLabelRule(string Keyword, string Label);

/// <summary>
/// 把额度面板的纯文本切成额度窗口。四个 Web 源的 DOM 结构不同，但都遵循同一种排版：
/// 一行标题（可能带分组）后面跟着百分比与重置倒计时，因此用同一套行扫描逻辑解析。
/// </summary>
/// <remarks>
/// 支持的排版形态：
/// <list type="bullet">
/// <item>标题与百分比同行：<c>每周限额 72%</c>；</item>
/// <item>标题单独一行，百分比在下一行：<c>Weekly Limit Remaining</c> / <c>74%</c>；</item>
/// <item>重置倒计时单独一行，跟随在数值之后。</item>
/// </list>
/// 解析不到标签的百分比行会被丢弃，宁可不展示也不猜一个错误的分组。
/// </remarks>
internal static class QuotaTextLines
{
    /// <summary>按规则扫描文本，收集额度窗口。</summary>
    /// <param name="text">面板纯文本，可以为 <see langword="null"/>。</param>
    /// <param name="rules">标签关键词规则，按优先级排列。</param>
    /// <param name="groupSelector">识别分组标题行的回调；不是分组行时返回 <see langword="null"/>。</param>
    /// <param name="now">当前时刻，用于把倒计时换算成时刻。</param>
    /// <returns>额度窗口列表；没有可识别内容时为空集合。</returns>
    internal static List<QuotaWindow> Collect(
        string? text,
        IReadOnlyList<QuotaLabelRule> rules,
        Func<string, string?>? groupSelector,
        DateTimeOffset now)
    {
        var windows = new List<QuotaWindow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(text))
        {
            return windows;
        }

        string? group = null;
        string? pendingLabel = null;
        string? pendingReset = null;

        foreach (string rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            double? percent = AiQuotaText.TryReadPercent(line);
            string? matchedLabel = MatchLabel(line, rules);

            // 分组标题行不会同时带百分比；纯标题行才切换当前分组。
            if (percent is null && matchedLabel is null && groupSelector?.Invoke(line) is string detectedGroup)
            {
                group = detectedGroup;
                pendingLabel = null;
                pendingReset = null;
                continue;
            }

            string? resetText = AiQuotaText.ExtractResetText(line);
            if (resetText is not null)
            {
                // 去掉倒计时里的时长后仍能找到标签，说明这行是「标签 + 重置时间」；
                // 找不到标签（例如「Resets in 5 hours」里的 5 hours 撞上了 5 小时规则）
                // 就按纯倒计时处理，补到上一个窗口上。
                bool isPureResetLine = percent is null
                    && (matchedLabel is null || MatchLabel(AiQuotaText.RemoveDurations(line), rules) is null);

                if (isPureResetLine && pendingLabel is null && windows.Count > 0)
                {
                    AttachReset(windows[^1], resetText, now);
                    continue;
                }

                pendingReset = resetText;
            }

            if (matchedLabel is not null)
            {
                pendingLabel = matchedLabel;
            }

            if (percent is not double percentValue)
            {
                continue;
            }

            string? label = matchedLabel ?? pendingLabel;
            if (label is null)
            {
                // 没有归属的百分比：丢弃，避免把进度条边上的杂项数字当成额度。
                pendingReset = null;
                continue;
            }

            double? remaining = AiQuotaText.ToRemainingPercent(line, percentValue);
            if (remaining is null)
            {
                continue;
            }

            string key = $"{group ?? string.Empty}\u001f{label}";
            if (seen.Add(key))
            {
                var window = new QuotaWindow
                {
                    Group = group,
                    Label = label,
                    RemainingPercent = Math.Clamp(remaining.Value, 0.0, 100.0),
                };

                if (pendingReset is not null)
                {
                    AttachReset(window, pendingReset, now);
                }

                windows.Add(window);
            }

            pendingLabel = null;
            pendingReset = null;
        }

        return windows;
    }

    /// <summary>按规则匹配标签，返回第一个命中的中文标签。</summary>
    /// <param name="line">文本行。</param>
    /// <param name="rules">标签关键词规则。</param>
    private static string? MatchLabel(string line, IReadOnlyList<QuotaLabelRule> rules)
    {
        foreach (QuotaLabelRule rule in rules)
        {
            if (line.Contains(rule.Keyword, StringComparison.OrdinalIgnoreCase))
            {
                return rule.Label;
            }
        }

        return null;
    }

    /// <summary>给窗口补上重置文案与换算后的时刻。</summary>
    /// <param name="window">目标窗口。</param>
    /// <param name="resetText">重置文案。</param>
    /// <param name="now">当前时刻。</param>
    private static void AttachReset(QuotaWindow window, string resetText, DateTimeOffset now)
    {
        if (window.ResetInText.Length > 0)
        {
            return;
        }

        window.ResetInText = resetText;

        if (!AiQuotaText.TryParseReset(resetText, now, out DateTimeOffset at, out ResetTimePrecision precision))
        {
            return;
        }

        window.ResetsAt = at;
        window.ResetPrecision = precision;

        TimeSpan countdown = at - now;
        window.ResetCountdown = countdown > TimeSpan.Zero
            ? AiQuotaText.AlignDown(countdown, precision)
            : null;
    }
}
