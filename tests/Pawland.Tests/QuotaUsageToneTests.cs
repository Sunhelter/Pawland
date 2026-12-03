using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 额度三档语义色的档位判定（ADR-0006）：按已用比例切绿 / 黄 / 红，
/// 并覆盖剩余比例与已用比例的换算边界。
/// </summary>
public sealed class QuotaUsageToneTests
{
    [Theory]
    [InlineData(0.0)]
    [InlineData(42.5)]
    [InlineData(79.9)]
    public void FromUsed_BelowCaution_IsSuccess(double used)
        => Assert.Equal(QuotaUsageTone.Success, QuotaUsage.FromUsed(used));

    [Theory]
    [InlineData(80.0)]
    [InlineData(80.5)]
    [InlineData(99.0)]
    [InlineData(99.9)]
    public void FromUsed_BetweenCautionAndCritical_IsCaution(double used)
        => Assert.Equal(QuotaUsageTone.Caution, QuotaUsage.FromUsed(used));

    [Theory]
    [InlineData(100.0)]
    [InlineData(100.5)]
    [InlineData(180.0)]
    public void FromUsed_AtOrAboveCritical_IsCritical(double used)
        => Assert.Equal(QuotaUsageTone.Critical, QuotaUsage.FromUsed(used));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-12.0)]
    public void FromUsed_NonFiniteOrNegative_IsSuccess(double used)
        => Assert.Equal(QuotaUsageTone.Success, QuotaUsage.FromUsed(used));

    [Fact]
    public void Thresholds_MatchDesignSpec()
    {
        Assert.Equal(80.0, QuotaUsage.CautionUsedPercent);
        Assert.Equal(100.0, QuotaUsage.CriticalUsedPercent);
    }

    [Fact]
    public void UsedPercent_SubtractsRemainingFromHundred()
    {
        Assert.Equal(20.0, QuotaUsage.UsedPercent(80.0)!.Value, 6);
        Assert.Equal(80.0, QuotaUsage.UsedPercent(20.0)!.Value, 6);
        Assert.Equal(100.0, QuotaUsage.UsedPercent(0.0)!.Value, 6);
        Assert.Equal(105.0, QuotaUsage.UsedPercent(-5.0)!.Value, 6);
        Assert.Equal(-20.0, QuotaUsage.UsedPercent(120.0)!.Value, 6);
    }

    [Fact]
    public void UsedPercent_MissingOrNaN_ReturnsNull()
    {
        Assert.Null(QuotaUsage.UsedPercent(null));
        Assert.Null(QuotaUsage.UsedPercent(double.NaN));
        Assert.Null(QuotaUsage.UsedPercent(double.NegativeInfinity));
    }

    [Theory]
    [InlineData(20.1, QuotaUsageTone.Success)]
    [InlineData(20.0, QuotaUsageTone.Caution)]
    [InlineData(1.0, QuotaUsageTone.Caution)]
    [InlineData(0.0, QuotaUsageTone.Critical)]
    [InlineData(-1.0, QuotaUsageTone.Critical)]
    public void FromRemaining_ConvertsThenClassifies(double remaining, QuotaUsageTone expected)
        => Assert.Equal(expected, QuotaUsage.FromRemaining(remaining));

    [Fact]
    public void FromRemaining_MissingValue_StaysSuccess()
    {
        Assert.Equal(QuotaUsageTone.Success, QuotaUsage.FromRemaining(null));
        Assert.Equal(QuotaUsageTone.Success, QuotaUsage.FromRemaining(double.NaN));
    }

    [Fact]
    public void FillPercent_ClampsIntoVisibleRange()
    {
        Assert.Equal(80.0, QuotaUsage.FillPercent(20.0), 6);
        Assert.Equal(100.0, QuotaUsage.FillPercent(0.0), 6);
        Assert.Equal(100.0, QuotaUsage.FillPercent(-8.0), 6);
        Assert.Equal(0.0, QuotaUsage.FillPercent(120.0), 6);
        Assert.Equal(0.0, QuotaUsage.FillPercent(null), 6);
    }
}
