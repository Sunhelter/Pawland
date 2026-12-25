using Pawland.Core.Diagnostics;

namespace Pawland.Tests;

/// <summary>
/// 日志脱敏与错误体摘要工具测试
/// </summary>
public sealed class LogRedactorTests
{
    [Theory]
    [InlineData("a@example.com", "a***@example.com")]
    [InlineData("ab@example.com", "a***@example.com")]
    [InlineData("abc@example.com", "ab***@example.com")]
    [InlineData("alice.smith@example.org", "al***@example.org")]
    [InlineData("  bob@sub.example.com  ", "bo***@sub.example.com")]
    public void MaskEmail_MasksValidAddresses(string raw, string expected)
    {
        Assert.Equal(expected, LogRedactor.MaskEmail(raw));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-an-email")]
    [InlineData("@example.com")]
    [InlineData("alice@")]
    [InlineData("alice@localhost")]
    [InlineData("alice@.example.com")]
    [InlineData("alice@example.com.")]
    [InlineData("alice@example..com")]
    [InlineData("a@b@example.com")]
    [InlineData("alice smith@example.com")]
    public void MaskEmail_ReturnsEmptyForInvalidInput(string? raw)
    {
        Assert.Equal(string.Empty, LogRedactor.MaskEmail(raw));
    }

    [Fact]
    public void FormatHttpTarget_StripsQueryAndFragmentAndMasksQWeatherHost()
    {
        Uri qweather = new("https://abc123.re.qweatherapi.com/v7/weather/now?location=101010100&key=secret#top");
        Uri qweatherPort = new("https://xyz.qweatherapi.com:8443/geo/v2/city/lookup?location=beijing");
        Uri local = new("http://127.0.0.1:19820/pair?code=PAIR_SECRET_123#section");
        Uri normal = new("https://api.example.com/v1/usage?token=tok_secret");

        Assert.Equal("https://***.qweatherapi.com/v7/weather/now", LogRedactor.FormatHttpTarget(qweather));
        Assert.Equal("https://***.qweatherapi.com:8443/geo/v2/city/lookup", LogRedactor.FormatHttpTarget(qweatherPort));
        Assert.Equal("http://127.0.0.1:19820/pair", LogRedactor.FormatHttpTarget(local));
        Assert.Equal("https://api.example.com/v1/usage", LogRedactor.FormatHttpTarget(normal));
        Assert.Equal(string.Empty, LogRedactor.FormatHttpTarget(null));

        Uri googleAvatar = new("https://lh3.googleusercontent.com/a/ACg8ocSecretUserHash123=s96-c?sz=64");
        Uri ggphtAvatar = new("https://yt3.ggpht.com/ytc/SecretChannelAvatar=s64-c-k-c0x00ffffff-no-rj");
        Assert.Equal("https://lh3.googleusercontent.com/[avatar]", LogRedactor.FormatHttpTarget(googleAvatar));
        Assert.Equal("https://yt3.ggpht.com/[avatar]", LogRedactor.FormatHttpTarget(ggphtAvatar));
    }

    [Fact]
    public void RedactSensitiveText_MasksAuthSchemesHeadersKeysEmailsAndNonLoopbackIpv4()
    {
        string raw = string.Join(
            '\n',
            "Authorization: Bearer sk-live-secret-123",
            "Auth2: SAPISIDHASH 1700000000_abcdef SAPISID1PHASH 1700000000_111111 SAPISID3PHASH 1700000000_222222",
            "Cookie: SID=sid_val; SAPISID=sap_val",
            "Set-Cookie: __Secure-1PSID=psid_val; HttpOnly",
            "X-Pawland-Token: paw_secret_tok",
            "X-QW-Api-Key: qw_secret_key",
            "query token=tok_1&api_key=k1&apikey=k2&secret=s1&password=p1&code=c1&sapisid=sa1&userToken=ut1&snlm0e=sn1",
            "user alice@example.com from 198.51.100.42 via 127.0.0.1:19820");

        string redacted = LogRedactor.RedactSensitiveText(raw, maxLength: 1000);

        Assert.DoesNotContain("sk-live-secret-123", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("1700000000_abcdef", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("1700000000_111111", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("1700000000_222222", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("sid_val", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("sap_val", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("psid_val", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("paw_secret_tok", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("qw_secret_key", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("tok_1", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("k1", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("k2", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("s1", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("p1", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("c1", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("sa1", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("ut1", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("sn1", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("alice@example.com", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("198.51.100.42", redacted, StringComparison.Ordinal);

        Assert.Contains("al***@example.com", redacted, StringComparison.Ordinal);
        Assert.Contains("[redacted-ip]", redacted, StringComparison.Ordinal);
        Assert.Contains("127.0.0.1:19820", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", redacted, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactSensitiveText_CollapsesControlCharsAndTruncatesWithEllipsis()
    {
        string input = "hello\t\r\n   \u0007world   1234567890";

        string full = LogRedactor.RedactSensitiveText(input, maxLength: 100);
        string truncated = LogRedactor.RedactSensitiveText(input, maxLength: 12);

        Assert.Equal("hello world 1234567890", full);
        Assert.EndsWith("…", truncated, StringComparison.Ordinal);
        Assert.True(truncated.Length <= 12);
    }

    [Fact]
    public void SummarizeErrorBody_ParsesGoogleXssiAndStandardJsonErrors()
    {
        const string googleObject =
            ")]}'\n"
            + """{"error":{"code":400,"status":"INVALID_ARGUMENT","message":"Invalid field for alice@example.com from 203.0.113.9"}}""";

        const string googleRpcArray =
            ")]}'\n"
            + """[["wrb.fr","rpcId123",null,null,null,[7,"PERMISSION_DENIED","Token expired Bearer tok_999"]]]""";

        const string flatDetail = """{"code":403,"detail":"Access denied for bob@example.com"}""";

        string objectSummary = LogRedactor.SummarizeErrorBody(googleObject);
        string rpcSummary = LogRedactor.SummarizeErrorBody(googleRpcArray);
        string detailSummary = LogRedactor.SummarizeErrorBody(flatDetail);

        Assert.Contains("400 INVALID_ARGUMENT", objectSummary, StringComparison.Ordinal);
        Assert.Contains("al***@example.com", objectSummary, StringComparison.Ordinal);
        Assert.Contains("[redacted-ip]", objectSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("alice@example.com", objectSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("203.0.113.9", objectSummary, StringComparison.Ordinal);

        Assert.Contains("7 PERMISSION_DENIED", rpcSummary, StringComparison.Ordinal);
        Assert.Contains("Bearer [redacted]", rpcSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("tok_999", rpcSummary, StringComparison.Ordinal);

        Assert.Contains("403", detailSummary, StringComparison.Ordinal);
        Assert.Contains("bo***@example.com", detailSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("bob@example.com", detailSummary, StringComparison.Ordinal);
    }

    [Fact]
    public void SummarizeErrorBody_RedactsPlainTextAndHandlesEmpty()
    {
        const string plainText = "Upstream failed: SAPISIDHASH 1700_secret token=abc123 client=192.0.2.88 user=alice@example.com";

        string summary = LogRedactor.SummarizeErrorBody(plainText, maxLength: 160);

        Assert.Contains("Upstream failed:", summary, StringComparison.Ordinal);
        Assert.Contains("SAPISIDHASH [redacted]", summary, StringComparison.Ordinal);
        Assert.Contains("token=[redacted]", summary, StringComparison.Ordinal);
        Assert.Contains("[redacted-ip]", summary, StringComparison.Ordinal);
        Assert.Contains("al***@example.com", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("1700_secret", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.88", summary, StringComparison.Ordinal);
        Assert.DoesNotContain("alice@example.com", summary, StringComparison.Ordinal);

        Assert.Equal(string.Empty, LogRedactor.SummarizeErrorBody(null));
        Assert.Equal(string.Empty, LogRedactor.SummarizeErrorBody("   )]}'   "));
    }

    [Fact]
    public void RedactSensitiveText_RedactsBillingPathsEbpWindowsUserDirAndNonLoopbackIPv6()
    {
        const string input =
            @"ebp=secret_ebp billingAccountId=1234-ABCD billingAccounts/9876-WXYZ path=C:\Users\alice\AppData\Local\Pawland ipv6=2001:db8::1 loop=::1";

        string result = LogRedactor.RedactSensitiveText(input, maxLength: 400);

        Assert.Contains("ebp=[redacted]", result, StringComparison.Ordinal);
        Assert.Contains("billingAccountId=[redacted]", result, StringComparison.Ordinal);
        Assert.Contains("billingAccounts/[redacted]", result, StringComparison.Ordinal);
        Assert.Contains(@"C:\Users\[user-dir]", result, StringComparison.Ordinal);
        Assert.Contains("ipv6=[redacted-ip]", result, StringComparison.Ordinal);
        Assert.Contains("loop=::1", result, StringComparison.Ordinal);
        Assert.DoesNotContain("secret_ebp", result, StringComparison.Ordinal);
        Assert.DoesNotContain("1234-ABCD", result, StringComparison.Ordinal);
        Assert.DoesNotContain("9876-WXYZ", result, StringComparison.Ordinal);
        Assert.DoesNotContain("alice", result, StringComparison.Ordinal);
        Assert.DoesNotContain("2001:db8::1", result, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactSensitiveText_HandlesSpacedWindowsUsernameAndMaxIntLength()
    {
        const string input = @"Failed to open C:\Users\John Doe\AppData\Local\Pawland\settings.json";

        string result = LogRedactor.RedactSensitiveText(input, maxLength: int.MaxValue);

        Assert.Contains(@"C:\Users\[user-dir]\AppData\Local\Pawland\settings.json", result, StringComparison.Ordinal);
        Assert.DoesNotContain("John", result, StringComparison.Ordinal);
        Assert.DoesNotContain("Doe", result, StringComparison.Ordinal);
    }

    [Fact]
    public void LogWriteException_RedactsSensitiveMessage()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
        try
        {
            var log = new Log(tempDir, LogLevel.Warning);
            var now = new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.FromHours(8));
            var ex = new InvalidOperationException(@"Failed reading C:\Users\alice\secret.txt with token=tok_abc");

            log.Write(now, LogLevel.Warning, "test", ex);

            string logFile = Directory.GetFiles(tempDir, "*.log").Single();
            string content = File.ReadAllText(logFile);
            Assert.Contains("[user-dir]", content, StringComparison.Ordinal);
            Assert.Contains("token=[redacted]", content, StringComparison.Ordinal);
            Assert.DoesNotContain("alice", content, StringComparison.Ordinal);
            Assert.DoesNotContain("tok_abc", content, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
