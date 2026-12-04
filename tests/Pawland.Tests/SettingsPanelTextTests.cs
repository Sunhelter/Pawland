using System.Globalization;
using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.Tests;

/// <summary>
/// 设置窗口抽出来的展示与校验辅助（ADR-0006、ADR-0007）：凭据只显示状态、额度明细只显示数值，
/// 以及和风天气 Host 的即时校验文案。
/// </summary>
public sealed class SettingsPanelTextTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 14, 0, 0, TimeSpan.FromHours(8));

    /// <summary>桥接状态行按本机时区格式化时刻，用当日本地时刻构造样本才不会随 CI 时区漂移。</summary>
    private static readonly DateTimeOffset LocalSyncAt = new(
        2026,
        12,
        4,
        15,
        42,
        0,
        TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 4, 0, 0, 0, DateTimeKind.Unspecified)));

    [Fact]
    public void FormatApiKeyState_NeverEchoesTheKey()
    {
        Assert.Equal(AiQuotaSettingsText.ApiKeyMissing, AiQuotaSettingsText.FormatApiKeyState(false));
        Assert.Equal(AiQuotaSettingsText.ApiKeyConfigured, AiQuotaSettingsText.FormatApiKeyState(true));
        Assert.Contains("Windows 本地加密", AiQuotaSettingsText.ApiKeyConfigured, StringComparison.Ordinal);
        Assert.DoesNotContain("DPAPI", AiQuotaSettingsText.ApiKeyConfigured, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FormatBridgeStatus_CoversFailurePairedAndUnpaired()
    {
        // 端口绑定失败优先展示原因：这时候「已配对」没有意义，脚本根本连不上。
        Assert.Equal(
            "端口 19820 绑定失败（AddressAlreadyInUse），额度同步桥接未启动。",
            AiQuotaSettingsText.FormatBridgeStatus(
                paired: true,
                port: 0,
                "端口 19820 绑定失败（AddressAlreadyInUse），额度同步桥接未启动。",
                null,
                null,
                null));
        Assert.True(AiQuotaSettingsText.IsBridgeAlarm("端口 19820 绑定失败。"));

        Assert.Equal(
            AiQuotaSettingsText.BridgeUnpaired,
            AiQuotaSettingsText.FormatBridgeStatus(false, 19820, null, null, null, null));
        Assert.False(AiQuotaSettingsText.IsBridgeAlarm(null));

        Assert.Equal(
            "已配对 · 运行在 127.0.0.1:19820",
            AiQuotaSettingsText.FormatBridgeStatus(true, 19820, null, null, null, null));

        string synced = AiQuotaSettingsText.FormatBridgeStatus(
            true,
            19820,
            null,
            LocalSyncAt,
            AiQuotaProviderKind.GeminiWeb,
            "0.1.0");

        string clock = LocalSyncAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal($"已配对 · 运行在 127.0.0.1:19820 · 最近同步 {clock}（Gemini · v0.1.0）", synced);
    }

    [Fact]
    public void FormatBridgeStatus_OmitsSyncTimeWhenBridgeIsDown()
    {
        // 端口为 0 表示桥接没起来：状态行只能是「未配对」，不能接一段上一次的同步时刻。
        Assert.Equal(
            AiQuotaSettingsText.BridgeUnpaired,
            AiQuotaSettingsText.FormatBridgeStatus(
                paired: true,
                port: 0,
                failureReason: null,
                LocalSyncAt,
                AiQuotaProviderKind.GeminiWeb,
                "0.1.2"));
    }

    [Fact]
    public void FormatBridgeStatus_AppendsReportedPollInterval()
    {
        // 脚本上报过间隔：紧跟连接信息给出「脚本每 N 秒检查」，让用户知道倒计时是按什么算的。
        Assert.Equal(
            "已配对 · 运行在 127.0.0.1:19820 · 脚本每 60 秒检查",
            AiQuotaSettingsText.FormatBridgeStatus(true, 19820, null, null, null, null, 60));

        string clock = LocalSyncAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal(
            $"已配对 · 运行在 127.0.0.1:19820 · 脚本每 45 秒检查 · 最近同步 {clock}（Gemini · v0.3.0）",
            AiQuotaSettingsText.FormatBridgeStatus(
                true,
                19820,
                null,
                LocalSyncAt,
                AiQuotaProviderKind.GeminiWeb,
                "0.3.0",
                45));
    }

    [Fact]
    public void FormatBridgeStatus_IgnoresMissingOrMeaninglessPollInterval()
    {
        // 没上报、没配对或桥接没起来时都不该多出「脚本每 N 秒检查」这一句。
        const string paired = "已配对 · 运行在 127.0.0.1:19820";

        Assert.Equal(paired, AiQuotaSettingsText.FormatBridgeStatus(true, 19820, null, null, null, null, null));
        Assert.Equal(paired, AiQuotaSettingsText.FormatBridgeStatus(true, 19820, null, null, null, null, 0));
        Assert.Equal(paired, AiQuotaSettingsText.FormatBridgeStatus(true, 19820, null, null, null, null, -30));

        Assert.Equal(
            AiQuotaSettingsText.BridgeUnpaired,
            AiQuotaSettingsText.FormatBridgeStatus(false, 19820, null, null, null, null, 60));

        Assert.Equal(
            AiQuotaSettingsText.BridgeUnpaired,
            AiQuotaSettingsText.FormatBridgeStatus(true, 0, null, null, null, null, 60));
    }

    [Fact]
    public void FormatBridgeSnapshotStatus_UsesScriptSyncWording()
    {
        Assert.Equal(AiQuotaSettingsText.BridgeWaiting, AiQuotaSettingsText.FormatBridgeSnapshotStatus(null));

        var fresh = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            DisplayName = "Gemini",
            FetchedAt = LocalSyncAt,
            Succeeded = true,
            Windows = [new QuotaWindow { Label = "本周", RemainingPercent = 60.0 }],
        };

        // 成功时只给更新时间：同步方式统一写在卡片底部的 FormatSyncFooter 里，不再重复。
        string synced = AiQuotaSettingsText.FormatBridgeSnapshotStatus(fresh);
        string clock = LocalSyncAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal($"更新于 {clock}", synced);
        Assert.DoesNotContain("篡改猴脚本同步", synced, StringComparison.Ordinal);
        Assert.DoesNotContain("会话", synced, StringComparison.Ordinal);

        // 卡片中间那行只讲问题：成功留空，失败 / 过期照旧给原因。
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatBridgeIssueStatus(fresh));
        Assert.Equal(AiQuotaSettingsText.BridgeWaiting, AiQuotaSettingsText.FormatBridgeIssueStatus(null));
        Assert.Contains("重新登录", AiQuotaSettingsText.FormatBridgeIssueStatus(
            new AiQuotaSnapshot
            {
                Provider = AiQuotaProviderKind.StitchWeb,
                Succeeded = false,
                ErrorMessage = "Stitch 网页登录已失效，请在浏览器中重新登录 stitch.google.com 后重新同步。",
            }), StringComparison.Ordinal);

        var expired = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            FetchedAt = fresh.FetchedAt,
            Succeeded = false,
            ErrorMessage = "Gemini 网页登录已失效，请在浏览器中重新登录 gemini.google.com 后重新同步。",
        };

        string invalid = AiQuotaSettingsText.FormatBridgeSnapshotStatus(expired);
        Assert.Contains("重新登录", invalid, StringComparison.Ordinal);
        Assert.DoesNotContain("重新连接", invalid, StringComparison.Ordinal);

        var stale = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            FetchedAt = fresh.FetchedAt,
            Succeeded = true,
            IsStale = true,
            Windows = fresh.Windows,
        };

        string pending = AiQuotaSettingsText.FormatBridgeSnapshotStatus(stale);
        Assert.StartsWith(AiQuotaSettingsText.BridgeWaiting, pending, StringComparison.Ordinal);
        Assert.Contains(clock, pending, StringComparison.Ordinal);

        // 带失效原因时用分号接「当前显示…」，避免两句话粘成一句。
        var staleWithReason = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            FetchedAt = LocalSyncAt,
            Succeeded = true,
            IsStale = true,
            ErrorMessage = "Gemini 网页登录已失效，请在浏览器中重新登录 gemini.google.com 后重新同步。",
            Windows = fresh.Windows,
        };

        string withReason = AiQuotaSettingsText.FormatBridgeSnapshotStatus(staleWithReason);
        Assert.Contains("后重新同步；当前显示", withReason, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatWindowValue_UsesUsedPercentOrAmount()
    {
        // 剩余 77.6% 即已用 22.4%，进度条填充、档位与数值共用已用口径。
        Assert.Equal("22%", AiQuotaSettingsText.FormatWindowValue(new QuotaWindow { RemainingPercent = 77.6 }));

        Assert.Equal(
            "¥24.5",
            AiQuotaSettingsText.FormatWindowValue(new QuotaWindow { RemainingAmount = 24.5, Unit = "CNY" }));

        Assert.Equal(
            AiQuotaSettingsText.ValuePlaceholder,
            AiQuotaSettingsText.FormatWindowValue(new QuotaWindow()));
    }

    [Fact]
    public void FormatWindowCaption_AppendsUsedAndTotalForProgressWindows()
    {
        // Stitch 今日积分：65 / 400，已用 16%，标签后补一段整数明细。
        var stitch = new QuotaWindow
        {
            Label = "今日积分",
            RemainingPercent = 83.75,
            UsedAmount = 65,
            TotalAmount = 400,
            RemainingAmount = 335,
            Unit = "积分",
        };

        Assert.Equal("今日积分 · 65 / 400", AiQuotaSettingsText.FormatWindowCaption(stitch, Now));

        // 有重置时刻时明细在前、时刻在后。
        stitch.ResetsAt = Now.AddHours(3).AddMinutes(50);
        stitch.ResetPrecision = ResetTimePrecision.Minute;

        string caption = AiQuotaSettingsText.FormatWindowCaption(stitch, Now);
        Assert.StartsWith("今日积分 · 65 / 400 · ", caption, StringComparison.Ordinal);
        Assert.EndsWith(" 重置", caption, StringComparison.Ordinal);

        // 右侧数值仍是百分比口径。
        Assert.Equal("16%", AiQuotaSettingsText.FormatWindowValue(stitch));

        // 缺任一项明细就不补，保持原来的纯标签形态。
        Assert.Equal(
            "今日积分",
            AiQuotaSettingsText.FormatWindowCaption(
                new QuotaWindow { Label = "今日积分", RemainingPercent = 83.75, UsedAmount = 65 },
                Now));
        Assert.Equal(
            "今日积分",
            AiQuotaSettingsText.FormatWindowCaption(
                new QuotaWindow { Label = "今日积分", RemainingPercent = 83.75, TotalAmount = 400 },
                Now));
        Assert.Equal(
            "今日积分",
            AiQuotaSettingsText.FormatWindowCaption(
                new QuotaWindow { Label = "今日积分", RemainingPercent = 83.75, UsedAmount = 65, TotalAmount = 0 },
                Now));

        // 手改缓存可能造出负数：不展示「-1 / 400」这种明细。
        Assert.Equal(
            "今日积分",
            AiQuotaSettingsText.FormatWindowCaption(
                new QuotaWindow { Label = "今日积分", RemainingPercent = 83.75, UsedAmount = -1, TotalAmount = 400 },
                Now));

        // 没有百分比的余额窗口不是进度条窗口，不拼「已用 / 上限」。
        Assert.Equal(
            "余额",
            AiQuotaSettingsText.FormatWindowCaption(
                new QuotaWindow { Label = "余额", RemainingAmount = 12, UsedAmount = 65, TotalAmount = 400 },
                Now));
    }

    [Fact]
    public void FormatWindowSummary_EmbedsUsedAndTotalCompactly()
    {
        AiQuotaSnapshot snapshot = new()
        {
            Provider = AiQuotaProviderKind.StitchWeb,
            DisplayName = "Stitch",
            Windows =
            [
                new QuotaWindow
                {
                    Label = "今日积分",
                    RemainingPercent = 83.75,
                    UsedAmount = 65,
                    TotalAmount = 400,
                    Unit = "积分",
                },
            ],
        };

        Assert.Equal("今日积分 16%（65 / 400）", AiQuotaSettingsText.FormatWindowSummary(snapshot));

        // 没有明细字段时保持原来的「标签 百分比」。
        AiQuotaSnapshot plain = new()
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            Windows = [new QuotaWindow { Label = "5 小时", RemainingPercent = 64 }],
        };

        Assert.Equal("5 小时 36%", AiQuotaSettingsText.FormatWindowSummary(plain));
    }

    [Fact]
    public void ProviderMetadata_CoversStitchAndGoogleFamily()
    {
        Assert.Equal("Stitch", AiQuotaSettingsText.ProviderName(AiQuotaProviderKind.StitchWeb));
        Assert.Equal("Stitch", CapsuleSummary.DisplayNameOf(AiQuotaProviderKind.StitchWeb));
        Assert.Equal("ST", CapsuleSummary.MonogramOf(AiQuotaProviderKind.StitchWeb));

        // Stitch 按百分比参与双环与三档色，不做余额类主指标。
        Assert.False(CapsuleSummary.IsBalanceProvider(AiQuotaProviderKind.StitchWeb));

        int stitch = IndexOf(AiQuotaSettingsText.ProviderDisplayOrder, AiQuotaProviderKind.StitchWeb);
        int antigravity = IndexOf(AiQuotaSettingsText.ProviderDisplayOrder, AiQuotaProviderKind.AntigravityWeb);
        Assert.True(stitch > antigravity, "Stitch 应排在 Antigravity 之后");

        Assert.Equal(
            [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.AntigravityWeb, AiQuotaProviderKind.StitchWeb],
            AiQuotaSettingsText.GoogleProviders);
        Assert.All(AiQuotaSettingsText.GoogleProviders, kind => Assert.True(AiQuotaSettingsText.IsGoogleProvider(kind)));
        Assert.False(AiQuotaSettingsText.IsGoogleProvider(AiQuotaProviderKind.WorkBuddy));
        Assert.False(AiQuotaSettingsText.IsGoogleProvider(AiQuotaProviderKind.DeepSeekWeb));
        Assert.False(AiQuotaSettingsText.IsGoogleProvider(AiQuotaProviderKind.OpenCodeGo));
    }

    private static int IndexOf(IReadOnlyList<AiQuotaProviderKind> order, AiQuotaProviderKind kind)
    {
        for (int index = 0; index < order.Count; index++)
        {
            if (order[index] == kind)
            {
                return index;
            }
        }

        return -1;
    }

    [Fact]
    public void FormatSyncFooter_MergesSyncMethodAndUpdateTime()
    {
        string clock = LocalSyncAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        var web = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            FetchedAt = LocalSyncAt,
            Succeeded = true,
        };

        var apiKey = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            FetchedAt = LocalSyncAt,
            Succeeded = true,
        };

        // 两条来源只差更新方式：网页源讲篡改猴脚本，OpenCode Go 讲 API Key。
        Assert.Equal($"经篡改猴脚本同步 · 更新于 {clock}", AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.WorkBuddy, web));
        Assert.Equal($"经 API Key 同步 · 更新于 {clock}", AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.OpenCodeGo, apiKey));
        Assert.Equal("篡改猴脚本", AiQuotaSettingsText.SyncMethodOf(AiQuotaProviderKind.StitchWeb));
        Assert.Equal("API Key", AiQuotaSettingsText.SyncMethodOf(AiQuotaProviderKind.OpenCodeGo));

        // 没有快照或时间戳缺失时明确写「尚无同步记录」，不冒充刚同步过。
        Assert.Equal(
            "经篡改猴脚本同步 · 尚无同步记录",
            AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.GeminiWeb, null));
        Assert.Equal(
            "经 API Key 同步 · 尚无同步记录",
            AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.OpenCodeGo, new AiQuotaSnapshot()));
    }

    [Fact]
    public void FormatSyncStatus_ReportsProblemsOnly()
    {
        var fresh = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.OpenCodeGo,
            FetchedAt = LocalSyncAt,
            Succeeded = true,
        };

        // 成功不留状态行：时间已经写在底部那句里，重复一遍只会让卡片显得啰嗦。
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatSyncStatus(AiQuotaProviderKind.OpenCodeGo, fresh));
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatSyncStatus(
            AiQuotaProviderKind.GeminiWeb,
            new AiQuotaSnapshot { Provider = AiQuotaProviderKind.GeminiWeb, FetchedAt = LocalSyncAt, Succeeded = true }));

        // 失败仍然把原因写在卡片中间，不能因为收掉成功文案就一起吞掉。
        Assert.Equal(
            "OpenCode Go 额度接口返回 HTTP 500，请稍后重试。",
            AiQuotaSettingsText.FormatSyncStatus(
                AiQuotaProviderKind.OpenCodeGo,
                new AiQuotaSnapshot
                {
                    Provider = AiQuotaProviderKind.OpenCodeGo,
                    Succeeded = false,
                    ErrorMessage = "OpenCode Go 额度接口返回 HTTP 500，请稍后重试。",
                }));

        Assert.Equal(
            AiQuotaSettingsText.BridgeWaiting,
            AiQuotaSettingsText.FormatSyncStatus(AiQuotaProviderKind.GeminiWeb, null));

        // OpenCode Go 还没采集过时保留原来的引导语，不提浏览器与脚本。
        string apiKeyEmpty = AiQuotaSettingsText.FormatSyncStatus(AiQuotaProviderKind.OpenCodeGo, null);
        Assert.Contains("下方", apiKeyEmpty, StringComparison.Ordinal);
        Assert.DoesNotContain("篡改猴", apiKeyEmpty, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatGoogleTitle_UsesSharedLabelWhenPresent()
    {
        Assert.Equal(AiQuotaSettingsText.GoogleAccountTitle, AiQuotaSettingsText.FormatGoogleTitle(null));
        Assert.Equal(AiQuotaSettingsText.GoogleAccountTitle, AiQuotaSettingsText.FormatGoogleTitle("   "));
        Assert.Equal("Google 账号 · 个人", AiQuotaSettingsText.FormatGoogleTitle(" 个人 "));
    }

    [Fact]
    public void FormatGoogleScope_ListsAttachedSubProvidersInDisplayOrder()
    {
        // 传入顺序与杂乱来源都不影响输出：只看 Google 家族，并按展示顺序归一。
        Assert.Equal(
            "已接入 Gemini / Antigravity / Stitch",
            AiQuotaSettingsText.FormatGoogleScope(
            [
                AiQuotaProviderKind.StitchWeb,
                AiQuotaProviderKind.WorkBuddy,
                AiQuotaProviderKind.GeminiWeb,
                AiQuotaProviderKind.AntigravityWeb,
                AiQuotaProviderKind.GeminiWeb,
            ]));

        Assert.Equal(
            "已接入 Gemini / Stitch",
            AiQuotaSettingsText.FormatGoogleScope([AiQuotaProviderKind.StitchWeb, AiQuotaProviderKind.GeminiWeb]));

        // 一个都没接入时不能产出「已接入 」这样的半截文案。
        Assert.Equal("尚未接入子服务", AiQuotaSettingsText.FormatGoogleScope([]));
        Assert.Equal("尚未接入子服务", AiQuotaSettingsText.FormatGoogleScope([AiQuotaProviderKind.DeepSeekWeb]));
    }

    [Fact]
    public void FormatGoogleSubtitle_SummarizesEachAttachedProvider()
    {
        // Gemini 两个窗口按接口顺序给出已用比例；Stitch 补一段「65 / 400」积分明细。
        var snapshots = new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>
        {
            [AiQuotaProviderKind.GeminiWeb] = new()
            {
                Provider = AiQuotaProviderKind.GeminiWeb,
                Windows =
                [
                    new QuotaWindow { Label = "5 小时", RemainingPercent = 36 },
                    new QuotaWindow { Label = "每周", RemainingPercent = 8 },
                    new QuotaWindow { Label = "每月", RemainingPercent = 90 },
                ],
            },
            [AiQuotaProviderKind.StitchWeb] = new()
            {
                Provider = AiQuotaProviderKind.StitchWeb,
                Windows =
                [
                    new QuotaWindow
                    {
                        Label = "今日积分",
                        RemainingPercent = 83.75,
                        UsedAmount = 65,
                        TotalAmount = 400,
                        Unit = "积分",
                    },
                ],
            },
        };

        Assert.Equal(
            "Gemini 64% / 92% · Stitch 16%（65 / 400）",
            AiQuotaSettingsText.FormatGoogleSubtitle(
                [AiQuotaProviderKind.StitchWeb, AiQuotaProviderKind.GeminiWeb],
                snapshots));
    }

    [Fact]
    public void FormatGoogleSubtitle_FallsBackToScopeWithoutUsableValues()
    {
        // 一个快照都没有：退回接入范围，而不是留一行空白。
        Assert.Equal(
            "已接入 Gemini / Antigravity",
            AiQuotaSettingsText.FormatGoogleSubtitle(
                [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.AntigravityWeb],
                null));

        // 快照在但没有可用数值（采集失败、空窗口）同样退回接入范围。
        var empty = new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>
        {
            [AiQuotaProviderKind.GeminiWeb] = new()
            {
                Provider = AiQuotaProviderKind.GeminiWeb,
                Succeeded = false,
                Windows = [],
            },
        };

        Assert.Equal(
            "已接入 Gemini",
            AiQuotaSettingsText.FormatGoogleSubtitle([AiQuotaProviderKind.GeminiWeb], empty));

        // 只给了余额窗口没有百分比的快照也不进副标题。
        var amountOnly = new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>
        {
            [AiQuotaProviderKind.GeminiWeb] = new()
            {
                Provider = AiQuotaProviderKind.GeminiWeb,
                Windows = [new QuotaWindow { Label = "余额", RemainingAmount = 12, Unit = "CNY" }],
            },
        };

        Assert.Equal(
            "已接入 Gemini",
            AiQuotaSettingsText.FormatGoogleSubtitle([AiQuotaProviderKind.GeminiWeb], amountOnly));
    }

    [Fact]
    public void FormatGoogleFooter_PicksLatestSyncAcrossSubProviders()
    {
        var snapshots = new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>
        {
            [AiQuotaProviderKind.GeminiWeb] = new()
            {
                Provider = AiQuotaProviderKind.GeminiWeb,
                FetchedAt = LocalSyncAt.AddHours(-2),
            },
            [AiQuotaProviderKind.StitchWeb] = new()
            {
                Provider = AiQuotaProviderKind.StitchWeb,
                FetchedAt = LocalSyncAt,
            },
        };

        string clock = LocalSyncAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        string footer = AiQuotaSettingsText.FormatGoogleFooter(
            [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.StitchWeb],
            snapshots);

        // 接入范围已在摘要与子产品分块里说过，底部只留同步方式与时间。
        Assert.Equal($"经篡改猴脚本同步 · 更新于 {clock}", footer);
        Assert.Equal(LocalSyncAt, AiQuotaSettingsText.FindLatestGoogleSync(
            [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.StitchWeb],
            snapshots));

        // 还没同步过：只给等待提示，不再重复接入范围。
        Assert.Equal(
            AiQuotaSettingsText.BridgeWaiting,
            AiQuotaSettingsText.FormatGoogleFooter(
                [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.StitchWeb],
                null));
        Assert.Null(AiQuotaSettingsText.FindLatestGoogleSync([AiQuotaProviderKind.GeminiWeb], null));

        // 未接入的子产品即使有更新的快照也不参与底部时间：这里只剩 Gemini 自己的 13:42。
        string geminiClock = LocalSyncAt.AddHours(-2).ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal(
            $"经篡改猴脚本同步 · 更新于 {geminiClock}",
            AiQuotaSettingsText.FormatGoogleFooter(
                [AiQuotaProviderKind.GeminiWeb],
                snapshots));

        // 接入的子产品全都没有快照时退回等待脚本同步。
        Assert.Equal(
            AiQuotaSettingsText.BridgeWaiting,
            AiQuotaSettingsText.FormatGoogleFooter(
                [AiQuotaProviderKind.GeminiWeb],
                new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>()));
    }

    [Fact]
    public void FormatWindowDetail_AppendsPrecisionAwareCountdown()
    {
        var window = new QuotaWindow
        {
            RemainingPercent = 70,
            ResetsAt = Now.AddHours(2).AddMinutes(15),
            ResetPrecision = ResetTimePrecision.Minute,
        };

        Assert.Equal("30% · 2 小时 15 分后重置", AiQuotaSettingsText.FormatWindowDetail(window, Now));

        var noReset = new QuotaWindow { RemainingPercent = 70 };
        Assert.Equal("30%", AiQuotaSettingsText.FormatWindowDetail(noReset, Now));
    }

    [Fact]
    public void ProgressValue_ClampsUsedPercentAndFallsBackToZero()
    {
        Assert.Equal(100.0, AiQuotaSettingsText.ProgressValue(new QuotaWindow { RemainingPercent = -12 }));
        Assert.Equal(0.0, AiQuotaSettingsText.ProgressValue(new QuotaWindow { RemainingPercent = 140 }));
        Assert.Equal(58.0, AiQuotaSettingsText.ProgressValue(new QuotaWindow { RemainingPercent = 42 }));
        Assert.Equal(0.0, AiQuotaSettingsText.ProgressValue(new QuotaWindow { RemainingAmount = 8 }));
        Assert.True(AiQuotaSettingsText.IsProgressWindow(new QuotaWindow { RemainingPercent = 1 }));
        Assert.False(AiQuotaSettingsText.IsProgressWindow(new QuotaWindow { RemainingAmount = 1 }));
    }

    [Fact]
    public void FormatSnapshotStatus_ReportsFailureCacheAndSuccess()
    {
        Assert.Equal(
            "采集失败，请稍后重试。",
            AiQuotaSettingsText.FormatSnapshotStatus(new AiQuotaSnapshot { Succeeded = false }));

        Assert.Equal(
            "OpenCode Go 额度接口返回 HTTP 500，请稍后重试。",
            AiQuotaSettingsText.FormatSnapshotStatus(
                new AiQuotaSnapshot { Succeeded = false, ErrorMessage = "OpenCode Go 额度接口返回 HTTP 500，请稍后重试。" }));

        Assert.Equal(
            string.Empty,
            AiQuotaSettingsText.FormatSnapshotStatus(new AiQuotaSnapshot { Succeeded = true, FetchedAt = Now }));

        string stale = AiQuotaSettingsText.FormatSnapshotStatus(
            new AiQuotaSnapshot { Succeeded = true, IsStale = true, FetchedAt = Now });

        Assert.StartsWith("显示 ", stale, StringComparison.Ordinal);
        Assert.EndsWith(" 的缓存数据", stale, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatSnapshotStatus_StaleWithReason_ShowsReasonBeforeDataTime()
    {
        // 刷新失败后快照是「上次成功数据的过期副本」，Succeeded 仍为 true：
        // 状态行必须把失效原因放在前面，否则会话失效在界面上完全看不出来。
        string status = AiQuotaSettingsText.FormatSnapshotStatus(new AiQuotaSnapshot
        {
            Succeeded = true,
            IsStale = true,
            FetchedAt = Now,
            ErrorMessage = "Antigravity 网页会话已失效（HTTP 401），请在设置页「模型用量」中重新连接该账号。",
        });

        Assert.StartsWith(
            "Antigravity 网页会话已失效（HTTP 401），请在设置页「模型用量」中重新连接该账号；当前显示 ",
            status,
            StringComparison.Ordinal);
        Assert.EndsWith(" 的数据。", status, StringComparison.Ordinal);
        Assert.DoesNotContain("缓存数据", status, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatSnapshotTime_IsEmptyWithoutTimestamp()
    {
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatSnapshotTime(null));
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatSnapshotTime(new AiQuotaSnapshot()));

        // 展示的是本机时区的时刻，断言不能写死字符串：CI 跑在 UTC 上。
        string expected = string.Create(
            CultureInfo.CurrentCulture,
            $"更新于 {Now.ToLocalTime():HH:mm}");

        Assert.Equal(expected, AiQuotaSettingsText.FormatSnapshotTime(new AiQuotaSnapshot { FetchedAt = Now }));
    }

    [Fact]
    public void QWeatherHostText_RejectsEmptyAndInvalidAndNormalizesValid()
    {
        Assert.False(QWeatherHostText.TryDescribe(null, out string emptyHost, out string emptyMessage));
        Assert.Equal(string.Empty, emptyHost);
        Assert.Equal(QWeatherHostText.MissingMessage, emptyMessage);

        Assert.False(QWeatherHostText.TryDescribe("https://example.com/weather", out _, out string invalidMessage));
        Assert.Equal(QWeatherHostText.InvalidMessage, invalidMessage);

        Assert.True(QWeatherHostText.TryDescribe("https://ABCD.QWeatherAPI.com", out string host, out string okMessage));
        Assert.Equal("abcd.qweatherapi.com", host);
        Assert.Contains(host, okMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void SetProviderEnabled_TogglesEachKnownKind()
    {
        var settings = new AiQuotaSettings
        {
            GeminiWebEnabled = false,
            WorkBuddyEnabled = false,
            OpenCodeGoEnabled = false,
            AntigravityWebEnabled = false,
            DeepSeekWebEnabled = false,
        };

        foreach (AiQuotaProviderKind kind in Enum.GetValues<AiQuotaProviderKind>())
        {
            Assert.True(settings.SetProviderEnabled(kind, true));
            Assert.True(settings.IsProviderEnabled(kind));

            // 重复设置同一状态不再报告改动，避免设置页每次刷新都写盘。
            Assert.False(settings.SetProviderEnabled(kind, true));

            Assert.True(settings.SetProviderEnabled(kind, false));
            Assert.False(settings.IsProviderEnabled(kind));
        }

        Assert.False(settings.SetProviderEnabled((AiQuotaProviderKind)99, true));
    }
}
