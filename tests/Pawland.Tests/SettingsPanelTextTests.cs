using System.Globalization;
using System.Text.Json;
using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Security;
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

    [Fact]
    public void FormatApiKeyState_NeverEchoesTheKey()
    {
        Assert.Equal(AiQuotaSettingsText.ApiKeyMissing, AiQuotaSettingsText.FormatApiKeyState(false));
        Assert.Equal(AiQuotaSettingsText.ApiKeyConfigured, AiQuotaSettingsText.FormatApiKeyState(true));
    }

    [Fact]
    public void FormatSessionState_CoversMissingConnectedAndSavedAt()
    {
        Assert.Equal(
            AiQuotaSettingsText.SessionMissing,
            AiQuotaSettingsText.FormatSessionState(default));

        Assert.Equal(
            AiQuotaSettingsText.SessionConnected,
            AiQuotaSettingsText.FormatSessionState(new AiQuotaSessionState(true, null)));

        string withTime = AiQuotaSettingsText.FormatSessionState(
            new AiQuotaSessionState(true, new DateTimeOffset(2026, 12, 2, 6, 5, 0, TimeSpan.Zero)));

        Assert.StartsWith("已连接 · 保存于 ", withTime, StringComparison.Ordinal);
        Assert.DoesNotContain("Cookie", withTime, StringComparison.OrdinalIgnoreCase);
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
            "未找到远程调试端口。",
            AiQuotaSettingsText.FormatSnapshotStatus(
                new AiQuotaSnapshot { Succeeded = false, ErrorMessage = "未找到远程调试端口。" }));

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

    [Fact]
    public void ReadState_SeesStructuredSessionAndDeepSeekToken()
    {
        var store = new InMemorySecretStore();

        store.WriteString(
            SecretSlots.GeminiSession,
            JsonSerializer.Serialize(
                new
                {
                    cookieHeader = "SID=abc",
                    accountLabel = "zh***@gmail.com",
                    email = "zh@gmail.com",
                    baseUrl = "https://gemini.google.com/usage",
                    savedAt = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(8)),
                }));

        AiQuotaSessionState gemini = AiQuotaSessionMetadata.ReadState(store, AiQuotaProviderKind.GeminiWeb);
        Assert.True(gemini.HasSession);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.FromHours(8)), gemini.SavedAt);

        AiQuotaSessionState workBuddy = AiQuotaSessionMetadata.ReadState(store, AiQuotaProviderKind.WorkBuddy);
        Assert.False(workBuddy.HasSession);

        // DeepSeek 只存裸令牌，读不出保存时刻，但仍要如实报告「已连接」。
        store.WriteString(SecretSlots.DeepSeekWebSession, "token-123");
        AiQuotaSessionState deepSeek = AiQuotaSessionMetadata.ReadState(store, AiQuotaProviderKind.DeepSeekWeb);
        Assert.True(deepSeek.HasSession);
        Assert.Null(deepSeek.SavedAt);

        // OpenCode Go 只存 API Key，不属于网页会话。
        Assert.False(AiQuotaSessionMetadata.ReadState(store, AiQuotaProviderKind.OpenCodeGo).HasSession);

        Assert.True(AiQuotaSessionMetadata.ClearSession(store, AiQuotaProviderKind.GeminiWeb));
        Assert.False(AiQuotaSessionMetadata.ReadState(store, AiQuotaProviderKind.GeminiWeb).HasSession);
        Assert.False(AiQuotaSessionMetadata.ClearSession(store, AiQuotaProviderKind.GeminiWeb));
        Assert.False(AiQuotaSessionMetadata.ClearSession(store, AiQuotaProviderKind.OpenCodeGo));
    }

    [Fact]
    public void TryReadSavedAt_StillReturnsStructuredTimestamp()
    {
        var store = new InMemorySecretStore();
        var savedAt = new DateTimeOffset(2026, 12, 1, 9, 30, 0, TimeSpan.FromHours(8));

        store.WriteString(
            SecretSlots.WorkBuddySession,
            JsonSerializer.Serialize(new { cookieHeader = "a=b", savedAt }));

        Assert.Equal(savedAt, AiQuotaSessionMetadata.TryReadSavedAt(store, AiQuotaProviderKind.WorkBuddy));
        Assert.Null(AiQuotaSessionMetadata.TryReadSavedAt(store, AiQuotaProviderKind.OpenCodeGo));
    }
}
