using Pawland.Core.AiQuota.Bridge;
using Pawland.Core.Security;

namespace Pawland.Tests;

/// <summary>
/// 桥接配对状态机的测试（ADR-0008）：一次性配对码的有效期、单次消费、覆盖签发，
/// 持久令牌的落盘、校验与吊销。
/// </summary>
public sealed class QuotaBridgeAuthTests
{
    private readonly InMemorySecretStore _store = new();
    private readonly FakeClock _clock = new();

    [Fact]
    public void NewAuth_IsNotPairedAndWritesNothing()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);

        Assert.False(auth.IsPaired);
        Assert.False(auth.HasActivePairingCode);
        Assert.Equal(0, _store.Count);
        Assert.Null(_store.Read(SecretSlots.UserscriptBridgeToken));
    }

    [Fact]
    public void IssuePairingCode_ProducesUrlSafeRandomCode()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);

        string first = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        string second = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        // 128-bit → Base64Url 22 个字符；不含 '+'、'/' 与补位 '='，可以直接拼进 query。
        Assert.Equal(22, first.Length);
        Assert.Equal(22, second.Length);
        Assert.NotEqual(first, second);
        Assert.DoesNotContain('+', first);
        Assert.DoesNotContain('/', first);
        Assert.DoesNotContain('=', first);
        Assert.True(auth.HasActivePairingCode);
        Assert.False(auth.IsPaired);
    }

    [Fact]
    public void TryExchangePairingCode_IssuesPersistentTokenAndPersistsIt()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);
        string code = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        bool exchanged = auth.TryExchangePairingCode(code, out string token);

        Assert.True(exchanged);
        Assert.Equal(43, token.Length);
        Assert.True(auth.IsPaired);
        Assert.True(auth.TryValidateToken(token));
        Assert.Equal(token, _store.ReadString(SecretSlots.UserscriptBridgeToken));
        Assert.False(auth.HasActivePairingCode);
    }

    [Fact]
    public void TryExchangePairingCode_SecondUseIsRejected()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);
        string code = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        Assert.True(auth.TryExchangePairingCode(code, out string token));
        Assert.False(auth.TryExchangePairingCode(code, out string reused));

        Assert.Empty(reused);
        Assert.True(auth.TryValidateToken(token));
    }

    [Fact]
    public void TryExchangePairingCode_ExpiredCodeIsRejected()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);
        string code = auth.IssuePairingCode(TimeSpan.FromSeconds(120));

        _clock.Advance(TimeSpan.FromSeconds(121));

        Assert.False(auth.HasActivePairingCode);
        Assert.False(auth.TryExchangePairingCode(code, out string token));
        Assert.Empty(token);
        Assert.False(auth.IsPaired);
    }

    [Fact]
    public void IsActivePairingCode_ChecksWithoutConsuming()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);
        string code = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        Assert.True(auth.IsActivePairingCode(code));
        Assert.True(auth.IsActivePairingCode($"  {code}  "));
        Assert.False(auth.IsActivePairingCode(null));
        Assert.False(auth.IsActivePairingCode(string.Empty));
        Assert.False(auth.IsActivePairingCode(new string('A', code.Length)));

        // 只读核对不消费：同一枚码之后仍能正常兑换。
        Assert.True(auth.TryExchangePairingCode(code, out string token));
        Assert.True(auth.TryValidateToken(token));
        Assert.False(auth.IsActivePairingCode(code));
    }

    [Fact]
    public void IsActivePairingCode_ReissuedCodeMakesOldOneInactive()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);
        string oldCode = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        string newCode = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        Assert.False(auth.IsActivePairingCode(oldCode));
        Assert.True(auth.IsActivePairingCode(newCode));
    }

    [Fact]
    public void IsActivePairingCode_ExpiredCodeIsInactive()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);
        string code = auth.IssuePairingCode(TimeSpan.FromSeconds(120));

        _clock.Advance(TimeSpan.FromSeconds(121));

        Assert.False(auth.IsActivePairingCode(code));
    }

    [Fact]
    public void IssuePairingCode_ReplacesPreviousCode()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);
        string oldCode = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        string newCode = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        Assert.False(auth.TryExchangePairingCode(oldCode, out _));
        Assert.True(auth.TryExchangePairingCode(newCode, out string token));
        Assert.True(auth.TryValidateToken(token));
    }

    [Fact]
    public void TryExchangePairingCode_WrongCodeKeepsIssuedCodeUsable()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);
        string code = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);

        // 长度相同但内容不同的码、以及长度不同的码都不能通过。
        Assert.False(auth.TryExchangePairingCode(new string('A', code.Length), out _));
        Assert.False(auth.TryExchangePairingCode(code + "x", out _));
        Assert.False(auth.TryExchangePairingCode(null, out _));
        Assert.False(auth.TryExchangePairingCode("   ", out _));

        Assert.True(auth.TryExchangePairingCode(code, out string token));
        Assert.True(auth.TryValidateToken(token));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void IssuePairingCode_NonPositiveTtl_Throws(int seconds)
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);

        Assert.Throws<ArgumentOutOfRangeException>(() => auth.IssuePairingCode(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void TryValidateToken_RejectsMissingWrongAndPrefixTokens()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);
        string code = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        Assert.True(auth.TryExchangePairingCode(code, out string token));

        Assert.False(auth.TryValidateToken(null));
        Assert.False(auth.TryValidateToken(string.Empty));
        Assert.False(auth.TryValidateToken("   "));

        // 与真实令牌共享前缀（恒定时间比较不会因为前几位命中就提前返回）。
        Assert.False(auth.TryValidateToken(token[..^1] + (token[^1] == 'A' ? 'B' : 'A')));
        Assert.False(auth.TryValidateToken(new string('x', token.Length)));
        Assert.False(auth.TryValidateToken(token + "x"));

        Assert.True(auth.TryValidateToken(token));
    }

    [Fact]
    public void ResetToken_RevokesPersistedToken()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);
        string code = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        Assert.True(auth.TryExchangePairingCode(code, out string token));

        Assert.True(auth.ResetToken());

        Assert.False(auth.IsPaired);
        Assert.False(auth.TryValidateToken(token));
        Assert.Null(_store.Read(SecretSlots.UserscriptBridgeToken));

        // 吊销后可以重新配对，拿到的是另一枚令牌。
        string next = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        Assert.True(auth.TryExchangePairingCode(next, out string freshToken));
        Assert.NotEqual(token, freshToken);
    }

    [Fact]
    public void ResetToken_WhenNothingPaired_ReturnsFalse()
    {
        var auth = new QuotaBridgeAuth(_store, _clock.Read);

        Assert.False(auth.ResetToken());
        Assert.False(auth.IsPaired);
    }

    [Fact]
    public void Token_SurvivesAcrossInstances()
    {
        var first = new QuotaBridgeAuth(_store, _clock.Read);
        string code = first.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        Assert.True(first.TryExchangePairingCode(code, out string token));

        var second = new QuotaBridgeAuth(_store, _clock.Read);

        Assert.True(second.IsPaired);
        Assert.True(second.TryValidateToken(token));

        // 新实例重新签发配对码时沿用已有令牌，不再生成第二枚。
        string next = second.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        Assert.True(second.TryExchangePairingCode(next, out string sameToken));
        Assert.Equal(token, sameToken);
    }

    [Fact]
    public void IsPaired_WhenStoreUnreadable_TreatedAsUnpaired()
    {
        var auth = new QuotaBridgeAuth(new ThrowingSecretStore(), _clock.Read);

        Assert.False(auth.IsPaired);
        Assert.False(auth.TryValidateToken("any-token"));

        // 读失败不阻塞配对：仍能签发令牌并在本次运行内校验通过。
        string code = auth.IssuePairingCode(QuotaBridgeAuth.DefaultPairingCodeLifetime);
        Assert.True(auth.TryExchangePairingCode(code, out string token));
        Assert.True(auth.TryValidateToken(token));
    }

    /// <summary>读写都会失败的凭据存储，验证凭据目录不可用时仍能降级运行。</summary>
    private sealed class ThrowingSecretStore : ISecretStore
    {
        public byte[]? Read(string slot) => throw new IOException("凭据目录不可读。");

        public void Write(string slot, byte[] value) => throw new IOException("凭据目录不可写。");

        public bool Delete(string slot) => throw new IOException("凭据目录不可写。");
    }
}
