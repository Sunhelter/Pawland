using Pawland.Core.AiQuota;
using Pawland.Core.Capsules;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>收起态单源轮播状态机：三种模式、轮转回退与无快照空态（ADR-0007）。</summary>
public sealed class AiQuotaCarouselStateTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.FromHours(8));

    [Fact]
    public void OnLatestRefresh_SwitchesToRefreshedProvider()
    {
        AiQuotaCarouselState state = CreateState(AiQuotaCarouselMode.OnLatestRefresh);
        AiQuotaSnapshot[] snapshots = [Snapshot(AiQuotaProviderKind.GeminiWeb), Snapshot(AiQuotaProviderKind.WorkBuddy)];

        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(snapshots, Now));
        Assert.Equal(
            AiQuotaProviderKind.WorkBuddy,
            state.OnProviderRefreshed(snapshots, AiQuotaProviderKind.WorkBuddy, Now.AddMinutes(1)));
        Assert.Equal(Now.AddMinutes(1), state.SwitchedAt);
    }

    [Fact]
    public void OnLatestRefresh_DisabledOrMissingProvider_DoesNotTakeOver()
    {
        AiQuotaSettings settings = CreateSettings(AiQuotaCarouselMode.OnLatestRefresh);
        settings.WorkBuddyEnabled = false;
        var state = new AiQuotaCarouselState(settings);
        AiQuotaSnapshot[] snapshots = [Snapshot(AiQuotaProviderKind.GeminiWeb)];

        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(snapshots, Now));
        Assert.Equal(
            AiQuotaProviderKind.GeminiWeb,
            state.OnProviderRefreshed(snapshots, AiQuotaProviderKind.WorkBuddy, Now.AddMinutes(1)));
        Assert.Equal(Now, state.SwitchedAt);
    }

    [Fact]
    public void Timed_AdvancesOnlyAfterConfiguredIntervalAndWraps()
    {
        AiQuotaCarouselState state = CreateState(AiQuotaCarouselMode.Timed, 15);
        AiQuotaSnapshot[] snapshots =
        [
            Snapshot(AiQuotaProviderKind.GeminiWeb),
            Snapshot(AiQuotaProviderKind.WorkBuddy),
            Snapshot(AiQuotaProviderKind.DeepSeekWeb),
        ];

        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(snapshots, Now));
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(snapshots, Now.AddSeconds(14)));
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, state.Tick(snapshots, Now.AddSeconds(15)));
        Assert.Equal(AiQuotaProviderKind.DeepSeekWeb, state.Tick(snapshots, Now.AddSeconds(30)));
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(snapshots, Now.AddSeconds(45)));
    }

    [Fact]
    public void Timed_RefreshEvent_DoesNotSwitchProvider()
    {
        AiQuotaCarouselState state = CreateState(AiQuotaCarouselMode.Timed, 15);
        AiQuotaSnapshot[] snapshots = [Snapshot(AiQuotaProviderKind.GeminiWeb), Snapshot(AiQuotaProviderKind.WorkBuddy)];

        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(snapshots, Now));
        Assert.Equal(
            AiQuotaProviderKind.GeminiWeb,
            state.OnProviderRefreshed(snapshots, AiQuotaProviderKind.WorkBuddy, Now.AddSeconds(5)));
    }

    [Fact]
    public void Fixed_UsesConfiguredProviderAndFallsBackWhenMissing()
    {
        AiQuotaSettings settings = CreateSettings(AiQuotaCarouselMode.Fixed);
        settings.FixedCarouselProvider = AiQuotaProviderKind.WorkBuddy;
        var state = new AiQuotaCarouselState(settings);
        AiQuotaSnapshot[] both = [Snapshot(AiQuotaProviderKind.GeminiWeb), Snapshot(AiQuotaProviderKind.WorkBuddy)];

        Assert.Equal(AiQuotaProviderKind.WorkBuddy, state.Tick(both, Now));

        AiQuotaSnapshot[] onlyGemini = [Snapshot(AiQuotaProviderKind.GeminiWeb)];
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(onlyGemini, Now.AddSeconds(1)));

        AiQuotaSnapshot[] onlyOpenCode = [Snapshot(AiQuotaProviderKind.OpenCodeGo)];
        settings.OpenCodeGoEnabled = true;
        Assert.Equal(AiQuotaProviderKind.OpenCodeGo, state.Tick(onlyOpenCode, Now.AddSeconds(2)));
    }

    [Fact]
    public void Fixed_SwitchesBackWhenConfiguredProviderBecomesAvailable()
    {
        AiQuotaSettings settings = CreateSettings(AiQuotaCarouselMode.Fixed);
        settings.FixedCarouselProvider = AiQuotaProviderKind.WorkBuddy;
        var state = new AiQuotaCarouselState(settings);
        AiQuotaSnapshot[] onlyGemini = [Snapshot(AiQuotaProviderKind.GeminiWeb)];
        AiQuotaSnapshot[] both =
        [
            Snapshot(AiQuotaProviderKind.GeminiWeb),
            Snapshot(AiQuotaProviderKind.WorkBuddy),
        ];

        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(onlyGemini, Now));
        Assert.Equal(AiQuotaProviderKind.WorkBuddy, state.Tick(both, Now.AddSeconds(1)));

        // 设置页实时改固定来源也要立即生效，不必等外部 Reset。
        settings.FixedCarouselProvider = AiQuotaProviderKind.GeminiWeb;
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(both, Now.AddSeconds(2)));
    }

    [Fact]
    public void Timed_WithSingleEligibleProvider_DoesNotRefreshSwitchedAtOnTick()
    {
        AiQuotaCarouselState state = CreateState(AiQuotaCarouselMode.Timed, 5);
        AiQuotaSnapshot[] snapshots = [Snapshot(AiQuotaProviderKind.GeminiWeb)];

        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(snapshots, Now));
        Assert.Equal(Now, state.SwitchedAt);
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(snapshots, Now.AddMinutes(10)));
        Assert.Equal(Now, state.SwitchedAt);
    }

    [Fact]
    public void Tick_WhenCurrentProviderDisabled_FallsBackToFirstEligible()
    {
        AiQuotaSettings settings = CreateSettings(AiQuotaCarouselMode.OnLatestRefresh);
        var state = new AiQuotaCarouselState(settings);
        AiQuotaSnapshot[] snapshots = [Snapshot(AiQuotaProviderKind.GeminiWeb), Snapshot(AiQuotaProviderKind.WorkBuddy)];

        Assert.Equal(AiQuotaProviderKind.WorkBuddy, state.OnProviderRefreshed(snapshots, AiQuotaProviderKind.WorkBuddy, Now));

        settings.WorkBuddyEnabled = false;
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(snapshots, Now.AddMinutes(1)));
    }

    [Fact]
    public void Tick_WhenNoSnapshotsOrAllDisabled_ReturnsNullAndResets()
    {
        AiQuotaCarouselState state = CreateState(AiQuotaCarouselMode.Timed);

        Assert.Null(state.Tick([], Now));
        Assert.Null(state.SwitchedAt);

        AiQuotaSnapshot[] snapshots = [Snapshot(AiQuotaProviderKind.GeminiWeb)];
        Assert.Equal(AiQuotaProviderKind.GeminiWeb, state.Tick(snapshots, Now));

        Assert.Null(state.Tick([], Now.AddSeconds(20)));
        Assert.Null(state.CurrentProvider);
    }

    [Fact]
    public void Reset_ClearsCurrentProvider()
    {
        AiQuotaCarouselState state = CreateState(AiQuotaCarouselMode.OnLatestRefresh);

        state.Tick([Snapshot(AiQuotaProviderKind.GeminiWeb)], Now);
        state.Reset();

        Assert.Null(state.CurrentProvider);
        Assert.Null(state.SwitchedAt);
    }

    private static AiQuotaSettings CreateSettings(
        AiQuotaCarouselMode mode,
        int intervalSeconds = AiQuotaSettings.DefaultCarouselIntervalSeconds) => new()
    {
        GeminiWebEnabled = true,
        WorkBuddyEnabled = true,
        DeepSeekWebEnabled = true,
        CarouselMode = mode,
        CarouselIntervalSeconds = intervalSeconds,
    };

    private static AiQuotaCarouselState CreateState(
        AiQuotaCarouselMode mode,
        int intervalSeconds = AiQuotaSettings.DefaultCarouselIntervalSeconds)
        => new(CreateSettings(mode, intervalSeconds));

    private static AiQuotaSnapshot Snapshot(AiQuotaProviderKind kind) => new()
    {
        Provider = kind,
        DisplayName = kind.ToString(),
        Succeeded = true,
        FetchedAt = Now,
        Windows = [new QuotaWindow { Label = "剩余", RemainingPercent = 50.0 }],
    };
}
