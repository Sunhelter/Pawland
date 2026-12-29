using System.Globalization;
using Pawland.Core.AiQuota;
using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.AiQuota.Providers;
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
            "0.1.0",
            now: LocalSyncAt);

        Assert.Equal("已配对 · 运行在 127.0.0.1:19820 · 最近同步 刚刚（Gemini · v0.1.0）", synced);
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
        Assert.Equal(
            "已配对 · 运行在 127.0.0.1:19820 · 脚本每 60 秒轮询",
            AiQuotaSettingsText.FormatBridgeStatus(true, 19820, null, null, null, null, 60));

        Assert.Equal(
            "已配对 · 运行在 127.0.0.1:19820 · 脚本每 45 秒轮询 · 最近同步 5 分钟前（Gemini · v0.3.0）",
            AiQuotaSettingsText.FormatBridgeStatus(
                true,
                19820,
                null,
                LocalSyncAt,
                AiQuotaProviderKind.GeminiWeb,
                "0.3.0",
                45,
                LocalSyncAt.AddMinutes(5)));
    }

    [Fact]
    public void FormatBridgeStatus_IgnoresMissingOrMeaninglessPollInterval()
    {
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
    public void ResolveBridgeScriptActivity_ClassifiesIdleOnlineAndStaleStates()
    {
        Assert.Equal(
            BridgeScriptActivity.Unavailable,
            AiQuotaSettingsText.ResolveBridgeScriptActivity(false, 19820, null, LocalSyncAt, 60, LocalSyncAt));

        Assert.Equal(
            BridgeScriptActivity.Unavailable,
            AiQuotaSettingsText.ResolveBridgeScriptActivity(true, 0, null, LocalSyncAt, 60, LocalSyncAt));

        Assert.Equal(
            BridgeScriptActivity.Unavailable,
            AiQuotaSettingsText.ResolveBridgeScriptActivity(true, 19820, "端口冲突", LocalSyncAt, 60, LocalSyncAt));

        Assert.Equal(
            BridgeScriptActivity.Idle,
            AiQuotaSettingsText.ResolveBridgeScriptActivity(true, 19820, null, null, 60, LocalSyncAt));

        TimeSpan grace = AiQuotaSettingsText.ComputeScriptGracePeriod(60);
        Assert.Equal(TimeSpan.FromSeconds(135), grace);

        Assert.Equal(
            BridgeScriptActivity.Online,
            AiQuotaSettingsText.ResolveBridgeScriptActivity(true, 19820, null, LocalSyncAt, 60, LocalSyncAt.Add(grace)));

        Assert.Equal(
            BridgeScriptActivity.Stale,
            AiQuotaSettingsText.ResolveBridgeScriptActivity(true, 19820, null, LocalSyncAt, 60, LocalSyncAt.Add(grace).AddSeconds(1)));
    }

    [Fact]
    public void FormatBridgeStatus_WithRuntimeState_ReflectsScriptHeartbeatAndOffline()
    {
        string idle = AiQuotaSettingsText.FormatBridgeStatus(
            paired: true,
            port: 19820,
            failureReason: null,
            state: QuotaBridgeRuntimeState.Empty,
            now: LocalSyncAt);
        Assert.Contains("未检测到脚本轮询", idle, StringComparison.Ordinal);

        var onlineState = new QuotaBridgeRuntimeState(
            LastSyncAt: LocalSyncAt,
            LastScriptVersion: "0.3.3",
            LastSyncedProvider: AiQuotaProviderKind.GeminiWeb,
            LastPlanCheckAt: LocalSyncAt.AddSeconds(40),
            ScriptPollIntervalSeconds: 60);

        string online = AiQuotaSettingsText.FormatBridgeStatus(
            paired: true,
            port: 19820,
            failureReason: null,
            state: onlineState,
            now: LocalSyncAt.AddSeconds(65));
        Assert.Equal(
            "脚本在线 · v0.3.3 · 心跳 25 秒前 · 每 60 秒轮询 · 最近同步 1 分钟前（Gemini）",
            online);

        string stale = AiQuotaSettingsText.FormatBridgeStatus(
            paired: true,
            port: 19820,
            failureReason: null,
            state: onlineState,
            now: LocalSyncAt.AddMinutes(5));
        Assert.Equal(
            "脚本已离线 · v0.3.3 · 上次心跳 4 分钟前 · 请保持已匹配网页开启 · 最近同步 5 分钟前（Gemini）",
            stale);
    }

    [Fact]
    public void FormatBridgeStatus_DistinguishesExtensionAndUserscriptClientKind()
    {
        var extensionState = new QuotaBridgeRuntimeState(
            LastSyncAt: LocalSyncAt,
            LastScriptVersion: "1.0.0",
            LastSyncedProvider: AiQuotaProviderKind.GeminiWeb,
            LastPlanCheckAt: LocalSyncAt.AddSeconds(40),
            ScriptPollIntervalSeconds: 30,
            ClientKind: QuotaBridgeProtocol.ClientKindExtension);

        string extensionOnline = AiQuotaSettingsText.FormatBridgeStatus(
            paired: true,
            port: 19820,
            failureReason: null,
            state: extensionState,
            now: LocalSyncAt.AddSeconds(65));
        Assert.Equal(
            "扩展在线 · v1.0.0 · 心跳 25 秒前 · 每 30 秒轮询 · 最近同步 1 分钟前（Gemini）",
            extensionOnline);

        string extensionStale = AiQuotaSettingsText.FormatBridgeStatus(
            paired: true,
            port: 19820,
            failureReason: null,
            state: extensionState,
            now: LocalSyncAt.AddMinutes(5));
        Assert.Equal(
            "扩展已离线 · v1.0.0 · 上次心跳 4 分钟前 · 请确认浏览器正在运行 · 最近同步 5 分钟前（Gemini）",
            extensionStale);

        var extensionIdle = new QuotaBridgeRuntimeState(
            LastSyncAt: null,
            LastScriptVersion: "1.0.0",
            LastSyncedProvider: null,
            LastPlanCheckAt: null,
            ScriptPollIntervalSeconds: 30,
            ClientKind: QuotaBridgeProtocol.ClientKindExtension);
        Assert.Equal(
            "已配对 · v1.0.0 · 未检测到扩展轮询（请确认浏览器正在运行）",
            AiQuotaSettingsText.FormatBridgeStatus(true, 19820, null, extensionIdle, LocalSyncAt));

        var userscriptState = extensionState with { ClientKind = QuotaBridgeProtocol.ClientKindUserscript };
        Assert.StartsWith(
            "脚本在线 · v1.0.0",
            AiQuotaSettingsText.FormatBridgeStatus(true, 19820, null, userscriptState, LocalSyncAt.AddSeconds(65)),
            StringComparison.Ordinal);
        Assert.StartsWith(
            "脚本已离线 · v1.0.0",
            AiQuotaSettingsText.FormatBridgeStatus(true, 19820, null, userscriptState, LocalSyncAt.AddMinutes(5)),
            StringComparison.Ordinal);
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
        string synced = AiQuotaSettingsText.FormatBridgeSnapshotStatus(fresh, LocalSyncAt);
        Assert.Equal("刚刚更新", synced);
        Assert.Equal("5 分钟前更新", AiQuotaSettingsText.FormatBridgeSnapshotStatus(fresh, LocalSyncAt.AddMinutes(5)));
        Assert.DoesNotContain("篡改猴脚本同步", synced, StringComparison.Ordinal);
        Assert.DoesNotContain("会话", synced, StringComparison.Ordinal);

        string clock = LocalSyncAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        // 卡片中间那行只讲问题：成功留空，失败 / 过期照旧给原因。
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatBridgeIssueStatus(fresh, LocalSyncAt));
        Assert.Equal(AiQuotaSettingsText.BridgeWaiting, AiQuotaSettingsText.FormatBridgeIssueStatus(null, LocalSyncAt));
        Assert.Contains("重新登录", AiQuotaSettingsText.FormatBridgeIssueStatus(
            new AiQuotaSnapshot
            {
                Provider = AiQuotaProviderKind.StitchWeb,
                Succeeded = false,
                ErrorMessage = "Stitch 网页登录已失效，请在浏览器中重新登录 stitch.google.com 后重新同步。",
            },
            LocalSyncAt), StringComparison.Ordinal);

        var expired = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            FetchedAt = fresh.FetchedAt,
            Succeeded = false,
            ErrorMessage = "Gemini 网页登录已失效，请在浏览器中重新登录 gemini.google.com 后重新同步。",
        };

        string invalid = AiQuotaSettingsText.FormatBridgeSnapshotStatus(expired, LocalSyncAt);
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

        string pending = AiQuotaSettingsText.FormatBridgeSnapshotStatus(stale, LocalSyncAt);
        Assert.StartsWith(AiQuotaSettingsText.BridgeWaiting, pending, StringComparison.Ordinal);
        Assert.Contains(clock, pending, StringComparison.Ordinal);

        // 带失效原因时以中文括号追加缓存时刻，不粘连正文。
        var staleWithReason = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GeminiWeb,
            FetchedAt = LocalSyncAt,
            Succeeded = true,
            IsStale = true,
            ErrorMessage = "Gemini 网页登录已失效，请在浏览器中重新登录 gemini.google.com 后重新同步。",
            Windows = fresh.Windows,
        };

        string withReason = AiQuotaSettingsText.FormatBridgeSnapshotStatus(staleWithReason, LocalSyncAt);
        Assert.Contains("后重新同步（缓存于 ", withReason, StringComparison.Ordinal);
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
        Assert.Equal("Google Flow", AiQuotaSettingsText.ProviderName(AiQuotaProviderKind.GoogleFlowWeb));
        Assert.Equal("Google Flow", CapsuleSummary.DisplayNameOf(AiQuotaProviderKind.GoogleFlowWeb));
        Assert.Equal("FL", CapsuleSummary.MonogramOf(AiQuotaProviderKind.GoogleFlowWeb));
        Assert.Equal("Gemini API", AiQuotaSettingsText.ProviderName(AiQuotaProviderKind.AiStudioBillingWeb));
        Assert.Equal("Gemini API", CapsuleSummary.DisplayNameOf(AiQuotaProviderKind.AiStudioBillingWeb));
        Assert.Equal("GA", CapsuleSummary.MonogramOf(AiQuotaProviderKind.AiStudioBillingWeb));

        // Stitch 按百分比参与双环与三档色；Flow 与 Gemini API 归入余额/积分类展示。
        Assert.False(CapsuleSummary.IsBalanceProvider(AiQuotaProviderKind.StitchWeb));
        Assert.True(CapsuleSummary.IsBalanceProvider(AiQuotaProviderKind.GoogleFlowWeb));
        Assert.True(CapsuleSummary.IsBalanceProvider(AiQuotaProviderKind.AiStudioBillingWeb));

        int stitch = IndexOf(AiQuotaSettingsText.ProviderDisplayOrder, AiQuotaProviderKind.StitchWeb);
        int antigravity = IndexOf(AiQuotaSettingsText.ProviderDisplayOrder, AiQuotaProviderKind.AntigravityWeb);
        Assert.True(stitch > antigravity, "Stitch 应排在 Antigravity 之后");
        Assert.Equal(8, AiQuotaSettingsText.ProviderDisplayOrder.Count);

        Assert.Equal(
            [
                AiQuotaProviderKind.GeminiWeb,
                AiQuotaProviderKind.AntigravityWeb,
                AiQuotaProviderKind.StitchWeb,
                AiQuotaProviderKind.GoogleFlowWeb,
                AiQuotaProviderKind.AiStudioBillingWeb,
            ],
            AiQuotaSettingsText.GoogleProviders);
        Assert.All(AiQuotaSettingsText.GoogleProviders, kind => Assert.True(AiQuotaSettingsText.IsGoogleProvider(kind)));
        Assert.False(AiQuotaSettingsText.IsGoogleProvider(AiQuotaProviderKind.WorkBuddy));
        Assert.False(AiQuotaSettingsText.IsGoogleProvider(AiQuotaProviderKind.DeepSeekWeb));
        Assert.False(AiQuotaSettingsText.IsGoogleProvider(AiQuotaProviderKind.OpenCodeGo));
    }

    [Fact]
    public void FormatWindowSummaryAndValue_FormatsFlowCreditsAndAiStudioBillingWithoutPercentageLeakage()
    {
        var flow = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.GoogleFlowWeb,
            DisplayName = "Google Flow",
            PlanName = "AI Ultra",
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = GoogleFlowWebQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 10050.0,
                    Unit = GoogleFlowWebQuotaProvider.CreditsUnit,
                },
            ],
        };
        Assert.Equal("剩余点数 10,050 点", AiQuotaSettingsText.FormatWindowSummary(flow));
        Assert.Null(AiQuotaSettingsText.FormatCardPaceBadge(flow, Now));

        var billing = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AiStudioBillingWeb,
            DisplayName = "Gemini API",
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.AvailableBalanceLabel,
                    RemainingAmount = 4.70,
                    UsedAmount = 5.30,
                    TotalAmount = 10.00,
                    RemainingPercent = 47.0,
                    Unit = "$",
                    ResetsAt = Now.AddDays(5),
                    ResetPrecision = ResetTimePrecision.Day,
                },
                new QuotaWindow
                {
                    Label = AiStudioBillingWebQuotaProvider.MonthlySpendLabel,
                    UsedAmount = 0.0,
                    Unit = "$",
                    ResetInText = "账面 $5.30 · 抵扣 $5.30",
                },
            ],
        };
        Assert.Equal("可用余额 $4.70 / $10.00 · 本月费用 $0.00", AiQuotaSettingsText.FormatWindowSummary(billing));
        Assert.Equal("$4.70", AiQuotaSettingsText.FormatWindowValue(billing.Windows[0], isBalanceProvider: true));
        Assert.Equal("$0.00", AiQuotaSettingsText.FormatWindowValue(billing.Windows[1]));
        Assert.Equal(
            new QuotaPaceBadge("7 天内过期 $4.70", QuotaPaceLevel.Fast),
            AiQuotaSettingsText.FormatCardPaceBadge(billing, Now));

        string subtitle = AiQuotaSettingsText.FormatGoogleSubtitle(
            [AiQuotaProviderKind.GoogleFlowWeb, AiQuotaProviderKind.AiStudioBillingWeb],
            new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>
            {
                [AiQuotaProviderKind.GoogleFlowWeb] = flow,
                [AiQuotaProviderKind.AiStudioBillingWeb] = billing,
            });
        Assert.Equal("Google Flow 10,050 点 · Gemini API $4.70 / $10.00", subtitle);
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

        // 网页源按客户端类型区分浏览器扩展、篡改猴脚本或通用浏览器；OpenCode Go 走 API Key。
        Assert.Equal("经浏览器同步 · 刚刚更新", AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.WorkBuddy, web, LocalSyncAt));
        Assert.Equal("经浏览器扩展同步 · 刚刚更新", AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.WorkBuddy, web, LocalSyncAt, "extension"));
        Assert.Equal("经篡改猴脚本同步 · 刚刚更新", AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.WorkBuddy, web, LocalSyncAt, "userscript"));
        Assert.Equal("经 API Key 同步 · 5 分钟前更新", AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.OpenCodeGo, apiKey, LocalSyncAt.AddMinutes(5)));
        Assert.Equal("浏览器", AiQuotaSettingsText.SyncMethodOf(AiQuotaProviderKind.StitchWeb));
        Assert.Equal("浏览器扩展", AiQuotaSettingsText.SyncMethodOf(AiQuotaProviderKind.StitchWeb, "extension"));
        Assert.Equal("篡改猴脚本", AiQuotaSettingsText.SyncMethodOf(AiQuotaProviderKind.StitchWeb, "userscript"));
        Assert.Equal("API Key", AiQuotaSettingsText.SyncMethodOf(AiQuotaProviderKind.OpenCodeGo));

        // 过期或跨日缓存须显式标出日期与过期提示。
        DateTimeOffset threeDaysLater = LocalSyncAt.AddDays(3);
        string dateClock = LocalSyncAt.ToLocalTime().ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal(
            $"经浏览器同步 · 缓存于 {dateClock} · 数据已过期",
            AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.WorkBuddy, web, threeDaysLater));

        // 没有快照或时间戳缺失时明确写「尚无同步记录」，不冒充刚同步过。
        Assert.Equal(
            "经浏览器同步 · 尚无同步记录",
            AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.GeminiWeb, null, LocalSyncAt));
        Assert.Equal(
            "经 API Key 同步 · 尚无同步记录",
            AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.OpenCodeGo, new AiQuotaSnapshot(), LocalSyncAt));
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
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatSyncStatus(AiQuotaProviderKind.OpenCodeGo, fresh, LocalSyncAt));
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatSyncStatus(
            AiQuotaProviderKind.GeminiWeb,
            new AiQuotaSnapshot { Provider = AiQuotaProviderKind.GeminiWeb, FetchedAt = LocalSyncAt, Succeeded = true },
            LocalSyncAt));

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

        string footer = AiQuotaSettingsText.FormatGoogleFooter(
            [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.StitchWeb],
            snapshots,
            LocalSyncAt);

        // 接入范围已在摘要与子产品分块里说过，底部只留同步方式与相对更新时间。
        Assert.Equal("经篡改猴脚本同步 · 刚刚更新", footer);
        Assert.Equal(LocalSyncAt, AiQuotaSettingsText.FindLatestGoogleSync(
            [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.StitchWeb],
            snapshots));

        // 还没同步过：只给等待提示，不再重复接入范围。
        Assert.Equal(
            AiQuotaSettingsText.BridgeWaiting,
            AiQuotaSettingsText.FormatGoogleFooter(
                [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.StitchWeb],
                null,
                LocalSyncAt));
        Assert.Null(AiQuotaSettingsText.FindLatestGoogleSync([AiQuotaProviderKind.GeminiWeb], null));

        // 未接入的子产品即使有更新的快照也不参与底部时间：这里只剩 Gemini 自己的 2 小时前。
        Assert.Equal(
            "经篡改猴脚本同步 · 2 小时前更新",
            AiQuotaSettingsText.FormatGoogleFooter(
                [AiQuotaProviderKind.GeminiWeb],
                snapshots,
                LocalSyncAt));

        // 跨日后所有子产品均已过期时显示日期与过期标记。
        DateTimeOffset laterDay = LocalSyncAt.AddDays(2);
        string dateClock = LocalSyncAt.ToLocalTime().ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
        Assert.Equal(
            $"经篡改猴脚本同步 · 缓存于 {dateClock} · 数据已过期",
            AiQuotaSettingsText.FormatGoogleFooter(
                [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.StitchWeb],
                snapshots,
                laterDay));

        // 接入的子产品全都没有快照时退回等待脚本同步。
        Assert.Equal(
            AiQuotaSettingsText.BridgeWaiting,
            AiQuotaSettingsText.FormatGoogleFooter(
                [AiQuotaProviderKind.GeminiWeb],
                new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>(),
                LocalSyncAt));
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
    public void FormatWindowDetail_WorkBuddyExpiringWindow_UsesExpirySuffix()
    {
        var expiring = new QuotaWindow
        {
            Label = WorkBuddyQuotaProvider.ExpiringSoonLabel,
            RemainingAmount = 75.5,
            Unit = WorkBuddyQuotaProvider.CreditUnit,
            ResetsAt = Now.AddDays(2).AddHours(5),
            ResetPrecision = ResetTimePrecision.Second,
        };

        Assert.Equal("75.5分 · 2 天 5 小时后过期", AiQuotaSettingsText.FormatWindowDetail(expiring, Now));

        var aiStudioExpiring = new QuotaWindow
        {
            Label = AiStudioBillingWebQuotaProvider.ExpiringSoonLabel,
            RemainingAmount = 8.0,
            Unit = "$",
            ResetsAt = Now.AddDays(3),
            ResetPrecision = ResetTimePrecision.Day,
        };
        Assert.Equal("$8.00 · 3 天后过期", AiQuotaSettingsText.FormatWindowDetail(aiStudioExpiring, Now));
        string elapsedDetail = AiQuotaSettingsText.FormatWindowElapsedDetail(aiStudioExpiring, Now);
        Assert.EndsWith("过期", elapsedDetail, StringComparison.Ordinal);
        Assert.DoesNotContain(" 过期", elapsedDetail, StringComparison.Ordinal);
        Assert.DoesNotContain(":", elapsedDetail, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatWindowSummary_WorkBuddy_ShowsTotalAndExpiring()
    {
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = true,
            Windows =
            [
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.ExpiringSoonLabel,
                    RemainingAmount = 75.5,
                    TotalAmount = 200.0,
                    RemainingPercent = 37.75,
                    Unit = "积分",
                },
                new QuotaWindow
                {
                    Label = WorkBuddyQuotaProvider.RemainingCreditsLabel,
                    RemainingAmount = 1010.33,
                    TotalAmount = 2000.0,
                    RemainingPercent = 50.5165,
                    Unit = "积分",
                },
            ],
        };

        Assert.Equal(
            "可用总积分 1010.33分 · 7 天内过期 75.5分",
            AiQuotaSettingsText.FormatWindowSummary(snapshot));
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
            AiQuotaSettingsText.FormatSnapshotStatus(new AiQuotaSnapshot { Succeeded = true, FetchedAt = Now }, Now));

        string stale = AiQuotaSettingsText.FormatSnapshotStatus(
            new AiQuotaSnapshot { Succeeded = true, IsStale = true, FetchedAt = Now },
            Now);

        Assert.StartsWith("缓存于 ", stale, StringComparison.Ordinal);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"缓存于 {Now.ToLocalTime():HH:mm}"),
            stale);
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
        },
        Now);

        Assert.StartsWith(
            "Antigravity 网页会话已失效（HTTP 401），请在设置页「模型用量」中重新连接该账号（缓存于 ",
            status,
            StringComparison.Ordinal);
        Assert.EndsWith("）。", status, StringComparison.Ordinal);
        Assert.DoesNotContain("缓存数据", status, StringComparison.Ordinal);
    }

    [Fact]
    public void FormatSnapshotTime_ShowsRelativeWhenFreshAndConcreteWhenExpired()
    {
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatSnapshotTime(null, Now));
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatSnapshotTime(new AiQuotaSnapshot(), Now));

        var snapshot = new AiQuotaSnapshot { FetchedAt = Now };
        Assert.Equal("刚刚更新", AiQuotaSettingsText.FormatSnapshotTime(snapshot, Now));
        Assert.Equal("1 分钟前更新", AiQuotaSettingsText.FormatSnapshotTime(snapshot, Now.AddMinutes(1)));
        Assert.Equal("5 分钟前更新", AiQuotaSettingsText.FormatSnapshotTime(snapshot, Now.AddMinutes(5)));

        // 过期后回退为带具体时间的缓存文案。
        string expectedExpired = string.Create(
            CultureInfo.InvariantCulture,
            $"缓存于 {Now.ToLocalTime():HH:mm} · 数据已过期");
        Assert.Equal(
            expectedExpired,
            AiQuotaSettingsText.FormatSnapshotTime(new AiQuotaSnapshot { FetchedAt = Now, IsStale = true }, Now));
    }

    [Fact]
    public void FormatTimestamp_IncludesDateAcrossDaysAndYears()
    {
        DateTimeOffset sameDay = Now.AddHours(-1);
        DateTimeOffset threeDaysAgo = Now.AddDays(-3);
        DateTimeOffset lastYear = Now.AddYears(-1);

        Assert.Equal(sameDay.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture), AiQuotaSettingsText.FormatTimestamp(sameDay, Now));
        Assert.Equal(threeDaysAgo.ToLocalTime().ToString("M月d日 HH:mm", CultureInfo.InvariantCulture), AiQuotaSettingsText.FormatTimestamp(threeDaysAgo, Now));
        Assert.Equal(lastYear.ToLocalTime().ToString("yyyy年M月d日 HH:mm", CultureInfo.InvariantCulture), AiQuotaSettingsText.FormatTimestamp(lastYear, Now));
    }

    [Fact]
    public void FormatWindowCaption_OmitsPastResetTimestamp()
    {
        var expiredWindow = new QuotaWindow
        {
            Label = "5 小时",
            RemainingPercent = 100.0,
            ResetsAt = Now.AddDays(-1),
            ResetPrecision = ResetTimePrecision.Second,
        };

        Assert.Equal("5 小时", AiQuotaSettingsText.FormatWindowCaption(expiredWindow, Now));
    }

    [Fact]
    public void FormatWindowText_NormalizesCachedAntigravityRemainingLabels()
    {
        var weekly = new QuotaWindow
        {
            Group = "Gemini Models",
            Label = "Weekly Limit Remaining",
            RemainingPercent = 80.0,
        };
        var fiveHour = new QuotaWindow
        {
            Group = "Gemini Models",
            Label = "Five Hour Limit Remaining",
            RemainingPercent = 92.0,
        };
        var snapshot = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.AntigravityWeb,
            Windows = [weekly, fiveHour],
        };

        Assert.Equal("每周", AiQuotaSettingsText.FormatWindowCaption(weekly, Now));
        Assert.Equal("5 小时", AiQuotaSettingsText.FormatWindowCaption(fiveHour, Now));
        Assert.Equal("5 小时 8% · 每周 20%", AiQuotaSettingsText.FormatWindowSummary(snapshot));

        var customGroup = new QuotaWindow
        {
            Group = "server-tool-search",
            Label = "本月",
            RemainingPercent = 75.0,
        };
        Assert.Equal("server-tool-search · 本月", AiQuotaSettingsText.FormatWindowCaption(customGroup, Now));

        var legacyGeminiWeekly = new QuotaWindow
        {
            Label = "本周",
            RemainingPercent = 99.0,
        };
        Assert.Equal("每周", AiQuotaSettingsText.FormatWindowCaption(legacyGeminiWeekly, Now));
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

    [Fact]
    public void GetReauthUrl_ReturnsExpectedLoginUrlForEachProvider()
    {
        Assert.Equal("https://gemini.google.com/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.GeminiWeb));
        Assert.Equal("https://gemini.google.com/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.GeminiWeb, 0));
        Assert.Equal("https://gemini.google.com/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.GeminiWeb, -1));
        Assert.Equal("https://gemini.google.com/u/2/app", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.GeminiWeb, 2));

        Assert.Equal("https://antigravity.google.com/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.AntigravityWeb));
        Assert.Equal("https://antigravity.google.com/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.AntigravityWeb, 1));

        Assert.Equal("https://stitch.google.com/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.StitchWeb));
        Assert.Equal("https://stitch.google.com/u/0/settings", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.StitchWeb, 0));
        Assert.Equal("https://stitch.google.com/u/3/settings", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.StitchWeb, 3));
        Assert.Equal("https://stitch.google.com/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.StitchWeb, -1));

        Assert.Equal("https://flow.google.com/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.GoogleFlowWeb));
        Assert.Equal("https://flow.google.com/u/0/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.GoogleFlowWeb, 0));
        Assert.Equal("https://flow.google.com/u/2/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.GoogleFlowWeb, 2));
        Assert.Equal("https://flow.google.com/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.GoogleFlowWeb, -1));

        Assert.Equal("https://aistudio.google.com/billing", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.AiStudioBillingWeb));
        Assert.Equal("https://aistudio.google.com/u/0/billing", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.AiStudioBillingWeb, 0));
        Assert.Equal("https://aistudio.google.com/u/2/billing", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.AiStudioBillingWeb, 2));
        Assert.Equal("https://aistudio.google.com/billing", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.AiStudioBillingWeb, -1));

        Assert.Equal("https://www.workbuddy.cn/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.WorkBuddy));
        Assert.Equal("https://platform.deepseek.com/", AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.DeepSeekWeb));

        Assert.Null(AiQuotaSettingsText.GetReauthUrl(AiQuotaProviderKind.OpenCodeGo));
        Assert.Null(AiQuotaSettingsText.GetReauthUrl((AiQuotaProviderKind)99));
    }

    [Fact]
    public void HasSyncError_DetectsFailedOrErrorMessageSnapshots()
    {
        Assert.False(AiQuotaSettingsText.HasSyncError(null));
        Assert.False(AiQuotaSettingsText.HasSyncError(new AiQuotaSnapshot { Succeeded = true }));
        Assert.False(AiQuotaSettingsText.HasSyncError(new AiQuotaSnapshot { Succeeded = true, ErrorMessage = "   " }));
        Assert.False(AiQuotaSettingsText.HasSyncError(new AiQuotaSnapshot { Succeeded = true, IsStale = true }));

        Assert.True(AiQuotaSettingsText.HasSyncError(new AiQuotaSnapshot { Succeeded = false }));
        Assert.True(AiQuotaSettingsText.HasSyncError(new AiQuotaSnapshot
        {
            Succeeded = true,
            IsStale = true,
            ErrorMessage = "WorkBuddy 网页登录已失效，请在浏览器中重新登录 workbuddy.cn 后重新同步。",
        }));
        Assert.True(AiQuotaSettingsText.HasSyncError(new AiQuotaSnapshot
        {
            Succeeded = true,
            ErrorMessage = "网络请求超时，请稍后重试。",
        }));
    }

    [Fact]
    public void FormatCardError_ReturnsTrimmedMessageOrFallback()
    {
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatCardError(null));
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatCardError(new AiQuotaSnapshot { Succeeded = true }));
        Assert.Equal(string.Empty, AiQuotaSettingsText.FormatCardError(new AiQuotaSnapshot { Succeeded = true, IsStale = true }));

        Assert.Equal(
            "WorkBuddy 网页登录已失效，请在浏览器中重新登录 workbuddy.cn 后重新同步。",
            AiQuotaSettingsText.FormatCardError(new AiQuotaSnapshot
            {
                Succeeded = true,
                IsStale = true,
                ErrorMessage = "  WorkBuddy 网页登录已失效，请在浏览器中重新登录 workbuddy.cn 后重新同步。  ",
            }));

        Assert.Equal(
            "最近一次同步失败，请在浏览器中重新登录后重试。",
            AiQuotaSettingsText.FormatCardError(new AiQuotaSnapshot { Succeeded = false }));
        Assert.Equal(
            "最近一次同步失败，请在浏览器中重新登录后重试。",
            AiQuotaSettingsText.FormatCardError(new AiQuotaSnapshot { Succeeded = false, ErrorMessage = "   " }));
    }

    [Fact]
    public void FormatSyncFooterAndGoogleFooter_DistinguishSyncErrorFromExpiry()
    {
        string clock = LocalSyncAt.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

        var cachedWithError = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            FetchedAt = LocalSyncAt,
            Succeeded = true,
            IsStale = true,
            ErrorMessage = "WorkBuddy 网页登录已失效，请在浏览器中重新登录 workbuddy.cn 后重新同步。",
        };
        Assert.Equal(
            $"经浏览器同步 · 缓存于 {clock} · 同步失败",
            AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.WorkBuddy, cachedWithError, LocalSyncAt));

        var firstSyncFailed = new AiQuotaSnapshot
        {
            Provider = AiQuotaProviderKind.WorkBuddy,
            Succeeded = false,
            ErrorMessage = "WorkBuddy 网页登录已失效。",
        };
        Assert.Equal(
            "经浏览器同步 · 同步失败",
            AiQuotaSettingsText.FormatSyncFooter(AiQuotaProviderKind.WorkBuddy, firstSyncFailed, LocalSyncAt));

        var googleMixed = new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>
        {
            [AiQuotaProviderKind.GeminiWeb] = new()
            {
                Provider = AiQuotaProviderKind.GeminiWeb,
                FetchedAt = LocalSyncAt,
                Succeeded = true,
            },
            [AiQuotaProviderKind.AntigravityWeb] = new()
            {
                Provider = AiQuotaProviderKind.AntigravityWeb,
                FetchedAt = LocalSyncAt,
                Succeeded = true,
                IsStale = true,
                ErrorMessage = "Antigravity 网页登录已失效。",
            },
        };
        Assert.Equal(
            "经篡改猴脚本同步 · 刚刚更新 · 部分同步失败",
            AiQuotaSettingsText.FormatGoogleFooter(
                [AiQuotaProviderKind.GeminiWeb, AiQuotaProviderKind.AntigravityWeb],
                googleMixed,
                LocalSyncAt));

        var googleAllFailed = new Dictionary<AiQuotaProviderKind, AiQuotaSnapshot>
        {
            [AiQuotaProviderKind.AntigravityWeb] = googleMixed[AiQuotaProviderKind.AntigravityWeb],
        };
        Assert.Equal(
            $"经篡改猴脚本同步 · 缓存于 {clock} · 同步失败",
            AiQuotaSettingsText.FormatGoogleFooter(
                [AiQuotaProviderKind.AntigravityWeb],
                googleAllFailed,
                LocalSyncAt));
    }
}
