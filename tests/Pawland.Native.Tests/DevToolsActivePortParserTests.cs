using Pawland.Native.Browser;

namespace Pawland.Native.Tests;

/// <summary>
/// <c>DevToolsActivePort</c> 解析的格式边界：换行风格、端口范围、UUID 路径与多余行。
/// 解析器不碰文件系统，测试不依赖本机是否安装浏览器。
/// </summary>
public sealed class DevToolsActivePortParserTests
{
    private const string Identifier = "0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b";
    private const string BrowserPath = $"/devtools/browser/{Identifier}";

    [Theory]
    [InlineData("9222\n" + BrowserPath)]
    [InlineData("9222\r\n" + BrowserPath)]
    [InlineData("9222\r\n" + BrowserPath + "\r\n")]
    [InlineData("9222\n" + BrowserPath + "\n")]
    public void TryParse_AcceptsStandardTwoLineFormats(string raw)
    {
        bool parsed = DevToolsActivePortParser.TryParse(raw, out int port, out string webSocketPath);

        Assert.True(parsed);
        Assert.Equal(9222, port);
        Assert.Equal(BrowserPath, webSocketPath);
    }

    [Theory]
    [InlineData("1025")]
    [InlineData("65535")]
    [InlineData("9222")]
    public void TryParse_AcceptsPortsInsideRange(string portText)
    {
        bool parsed = DevToolsActivePortParser.TryParse($"{portText}\n{BrowserPath}", out int port, out _);

        Assert.True(parsed);
        Assert.Equal(int.Parse(portText, System.Globalization.CultureInfo.InvariantCulture), port);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1024")]
    [InlineData("65536")]
    [InlineData("99999")]
    [InlineData("-1")]
    [InlineData("+9222")]
    [InlineData(" 9222")]
    [InlineData("9222 ")]
    [InlineData("abc")]
    [InlineData("9222.0")]
    [InlineData("")]
    public void TryParse_RejectsInvalidPort(string portText)
    {
        bool parsed = DevToolsActivePortParser.TryParse($"{portText}\n{BrowserPath}", out int port, out string webSocketPath);

        Assert.False(parsed);
        Assert.Equal(0, port);
        Assert.Equal(string.Empty, webSocketPath);
    }

    [Theory]
    [InlineData("/devtools/browser/not-a-uuid")]
    [InlineData("/devtools/browser/0f1e2d3c4b5a69788a9b0c1d2e3f4a5b")]
    [InlineData("/devtools/browser/{0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b}")]
    [InlineData("/devtools/browser/0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5")]
    [InlineData("/devtools/browser/0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b/extra")]
    [InlineData("/devtools/page/0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b")]
    [InlineData("devtools/browser/0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b")]
    [InlineData("ws://127.0.0.1:9222/devtools/browser/0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b")]
    [InlineData("")]
    public void TryParse_RejectsInvalidWebSocketPath(string path)
    {
        Assert.False(DevToolsActivePortParser.TryParse($"9222\n{path}", out _, out _));
    }

    [Theory]
    [InlineData("9222")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("9222\n")]
    [InlineData("9222\n\n")]
    public void TryParse_RejectsIncompleteContent(string? raw)
    {
        Assert.False(DevToolsActivePortParser.TryParse(raw, out _, out _));
    }

    [Fact]
    public void TryParse_RejectsExtraLines()
    {
        string raw = $"9222\n{BrowserPath}\n/devtools/browser/1a2b3c4d-5e6f-7a8b-9c0d-1e2f3a4b5c6d";

        Assert.False(DevToolsActivePortParser.TryParse(raw, out _, out _));
    }

    [Theory]
    [InlineData("9222\n" + BrowserPath + "\n\n")]
    [InlineData("9222\n" + BrowserPath + "\n   \n")]
    [InlineData("9222\n" + BrowserPath + "\n\t\n")]
    public void TryParse_RejectsTrailingBlankOrWhitespaceLines(string raw)
    {
        Assert.False(DevToolsActivePortParser.TryParse(raw, out _, out _));
    }

    [Fact]
    public void TryParse_RejectsBlankLineBetweenEntries()
    {
        Assert.False(DevToolsActivePortParser.TryParse($"9222\n\n{BrowserPath}", out _, out _));
    }

    [Fact]
    public void TryParse_RejectsThirdNonEmptyLine()
    {
        Assert.False(DevToolsActivePortParser.TryParse($"9222\n{BrowserPath}\nnull", out _, out _));
    }
}
