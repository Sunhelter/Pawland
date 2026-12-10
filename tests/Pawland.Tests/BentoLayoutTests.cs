using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 6 列 Bento 积木网格的跨度分配：默认每项 2 列，
/// 仅在行首连续两张余额卡且其后不再紧跟余额卡时并排铺成两张 3 列宽卡。
/// </summary>
public sealed class BentoLayoutTests
{
    [Fact]
    public void ComputeSpans_WithoutItems_ReturnsEmpty()
    {
        Assert.Empty(BentoLayout.ComputeSpans([]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void ComputeSpans_QuotaOnly_KeepsDefaultSpans(int count)
    {
        int[] spans = BentoLayout.ComputeSpans(QuotaItems(count));

        Assert.Equal(count, spans.Length);
        Assert.All(spans, span => Assert.Equal(BentoLayout.DefaultSpan, span));
    }

    [Fact]
    public void ComputeSpans_SingleBalanceCard_KeepsDefaultSpan()
    {
        Assert.Equal([2], BentoLayout.ComputeSpans([true]));
    }

    [Fact]
    public void ComputeSpans_TwoBalanceCardsAtRowStart_ExpandsToWideCards()
    {
        Assert.Equal([3, 3], BentoLayout.ComputeSpans([true, true]));
    }

    [Fact]
    public void ComputeSpans_ThreeConsecutiveBalanceCards_KeepsDefaultSpans()
    {
        // 第三张仍是余额卡时不成对，保持 2 列排在下一行行首。
        Assert.Equal([2, 2, 2], BentoLayout.ComputeSpans([true, true, true]));
    }

    [Fact]
    public void ComputeSpans_BalancePairFollowedByQuota_ExpandsPair()
    {
        Assert.Equal([3, 3, 2], BentoLayout.ComputeSpans([true, true, false]));
    }

    [Fact]
    public void ComputeSpans_ThreeQuotaThenTwoBalance_ExpandsTrailingPair()
    {
        // 前 3 张额度卡占满第一行，两张余额卡从第二行行首开始并排铺满。
        Assert.Equal([2, 2, 2, 3, 3], BentoLayout.ComputeSpans([false, false, false, true, true]));
    }

    [Fact]
    public void ComputeSpans_FourQuotaThenTwoBalance_KeepsBalanceCardsNarrow()
    {
        // 前 4 张额度卡让两张余额卡起于第 3 列，无法并排铺满一行，按 2 列排列。
        Assert.Equal([2, 2, 2, 2, 2, 2], BentoLayout.ComputeSpans([false, false, false, false, true, true]));
    }

    private static bool[] QuotaItems(int count) => new bool[count];
}
