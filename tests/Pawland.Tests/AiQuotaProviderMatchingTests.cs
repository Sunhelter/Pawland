using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 四个 Web 额度源的页面匹配规则（ADR-0007）：只看已打开的标签页，不主动导航，
/// 因此「哪些页面算目标页」必须明确且不写死任何组织 ID。
/// </summary>
public sealed class AiQuotaProviderMatchingTests
{
    [Theory]
    [InlineData("https://gemini.google.com/usage", true)]
    [InlineData("https://gemini.google.com/usage/", true)]
    [InlineData("https://gemini.google.com/u/2/usage", true)]
    [InlineData("https://gemini.google.com/u/12/usage/", true)]
    [InlineData("https://gemini.google.com/app", false)]
    [InlineData("https://gemini.google.com/u/usage", false)]
    [InlineData("https://gemini.google.com/u/abc/usage", false)]
    [InlineData("https://gmail.google.com/usage", false)]
    [InlineData("https://notgemini.google.com/usage", false)]
    public void GeminiWeb_MatchesUsagePage(string url, bool expected)
        => Assert.Equal(expected, GeminiWebQuotaProvider.IsUsagePage(new Uri(url)));

    [Fact]
    public void GeminiWeb_CookieFilterKeepsOnlyGoogleDomains()
    {
        Assert.True(GeminiWebQuotaProvider.IsAllowedCookieDomain("google.com"));
        Assert.True(GeminiWebQuotaProvider.IsAllowedCookieDomain(".google.com"));
        Assert.True(GeminiWebQuotaProvider.IsAllowedCookieDomain("gemini.google.com"));
        Assert.True(GeminiWebQuotaProvider.IsAllowedCookieDomain(".gemini.google.com"));

        Assert.False(GeminiWebQuotaProvider.IsAllowedCookieDomain(".youtube.com"));
        Assert.False(GeminiWebQuotaProvider.IsAllowedCookieDomain("accounts.google.com"));
        Assert.False(GeminiWebQuotaProvider.IsAllowedCookieDomain("google.com.evil.example"));
        Assert.False(GeminiWebQuotaProvider.IsAllowedCookieDomain(""));
        Assert.False(GeminiWebQuotaProvider.IsAllowedCookieDomain(null));
    }

    [Theory]
    [InlineData("https://www.workbuddy.cn/profile/plans-usage", true)]
    [InlineData("https://www.workbuddy.cn/profile/plans-usage#usage-detail", true)]
    [InlineData("https://workbuddy.cn/profile/plans-usage", true)]
    [InlineData("https://www.workbuddy.cn/settings", false)]
    [InlineData("https://www.codebuddy.cn/", true)]
    [InlineData("https://www.codebuddy.cn/profile/plans-usage", true)]
    [InlineData("https://codebuddy.cn/workspace/1", true)]
    [InlineData("https://workbuddy.cn.evil.example/profile/plans-usage", false)]
    public void WorkBuddy_MatchesUsagePage(string url, bool expected)
        => Assert.Equal(expected, WorkBuddyQuotaProvider.IsUsagePage(new Uri(url)));

    [Theory]
    [InlineData("https://opencode.ai/console/org_abc123/go", true)]
    [InlineData("https://opencode.ai/console/any-organization/go/", true)]
    [InlineData("https://www.opencode.ai/console/x/go", true)]
    [InlineData("https://opencode.ai/console/org_abc123", false)]
    [InlineData("https://opencode.ai/console/org_abc123/billing", false)]
    [InlineData("https://opencode.ai/console//go", false)]
    [InlineData("https://opencode.ai/go", false)]
    [InlineData("https://notopencode.ai/console/org/go", false)]
    public void OpenCodeGo_MatchesConsolePageDynamically(string url, bool expected)
        => Assert.Equal(expected, OpenCodeGoQuotaProvider.IsGoConsolePage(new Uri(url)));

    [Fact]
    public void OpenCodeGo_ConfiguredUrlTakesPriority()
    {
        var settings = new AiQuotaSettings
        {
            OpenCodeConsoleUrl = "https://opencode.ai/console/my-team/go",
        };

        Assert.True(OpenCodeGoQuotaProvider.MatchesConsolePage(
            new Uri("https://opencode.ai/console/my-team/go?tab=usage"),
            settings));
        Assert.True(OpenCodeGoQuotaProvider.MatchesConsolePage(
            new Uri("https://opencode.ai/console/my-team/go/"),
            settings));

        // 填了自定义地址后，其他组织的控制台页不再命中，避免读到别人的额度。
        Assert.False(OpenCodeGoQuotaProvider.MatchesConsolePage(
            new Uri("https://opencode.ai/console/another-team/go"),
            settings));
    }

    [Fact]
    public void OpenCodeGo_WithoutConfiguredUrl_MatchesAnyOrganization()
    {
        var settings = new AiQuotaSettings();

        Assert.True(OpenCodeGoQuotaProvider.MatchesConsolePage(
            new Uri("https://opencode.ai/console/another-team/go"),
            settings));
    }

    [Theory]
    [InlineData("https://antigravity.google.com/remote", true)]
    [InlineData("https://antigravity.google.com/remote/", true)]
    [InlineData("https://antigravity.google.com/remote?panel=usage", true)]
    [InlineData("https://antigravity.google.com/", false)]
    [InlineData("https://antigravity.google.com/settings", false)]
    [InlineData("https://antigravity.example.com/remote", false)]
    public void AntigravityWeb_MatchesRemotePage(string url, bool expected)
        => Assert.Equal(expected, AntigravityWebQuotaProvider.IsRemotePage(new Uri(url)));

    [Fact]
    public void Matching_RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => GeminiWebQuotaProvider.IsUsagePage(null!));
        Assert.Throws<ArgumentNullException>(() => WorkBuddyQuotaProvider.IsUsagePage(null!));
        Assert.Throws<ArgumentNullException>(() => OpenCodeGoQuotaProvider.IsGoConsolePage(null!));
        Assert.Throws<ArgumentNullException>(() => AntigravityWebQuotaProvider.IsRemotePage(null!));
        Assert.Throws<ArgumentNullException>(() => OpenCodeGoQuotaProvider.MatchesConsolePage(null!, new AiQuotaSettings()));
        Assert.Throws<ArgumentNullException>(() => OpenCodeGoQuotaProvider.MatchesConsolePage(new Uri("https://opencode.ai/"), null!));
    }
}
