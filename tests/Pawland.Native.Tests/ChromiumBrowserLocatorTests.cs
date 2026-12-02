using Pawland.Core.Settings;
using Pawland.Native.Browser;

namespace Pawland.Native.Tests;

/// <summary>
/// Chromium 端口文件定位的优先级与失败提示：Edge/Chrome 互为回退，自定义目录不回退。
/// 全部使用临时 `%LOCALAPPDATA%` 目录，不读取也不改动真实浏览器数据。
/// </summary>
public sealed class ChromiumBrowserLocatorTests : IDisposable
{
    private const string Identifier = "0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b";

    private readonly string _localAppData;

    public ChromiumBrowserLocatorTests()
    {
        _localAppData = Path.Combine(Path.GetTempPath(), "PawlandTests", Guid.NewGuid().ToString("N"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_localAppData))
            {
                Directory.Delete(_localAppData, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时目录清理失败不影响测试结论。
        }
    }

    [Fact]
    public void Locate_Edge_PrefersEdgeWhenBothExist()
    {
        WritePortFile("Microsoft", "Edge", 9222);
        WritePortFile("Google", "Chrome", 9333);
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Edge);

        Assert.Equal(ChromiumDiscoveryStatus.Found, result.Status);
        Assert.True(result.IsFound);
        Assert.NotNull(result.Endpoint);
        Assert.Equal(ChromiumBrowserKind.Edge, result.Endpoint!.Browser);
        Assert.Equal(9222, result.Endpoint.Port);
        Assert.Equal($"/devtools/browser/{Identifier}", result.Endpoint.WebSocketPath);
        Assert.Equal(locator.EdgePortFilePath, result.Endpoint.SourceFilePath);
        Assert.Equal(
            $"ws://127.0.0.1:9222/devtools/browser/{Identifier}",
            result.Endpoint.WebSocketUri.ToString());
    }

    [Fact]
    public void Locate_Edge_FallsBackToChromeWhenEdgeMissing()
    {
        WritePortFile("Google", "Chrome", 9333);
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Edge);

        Assert.Equal(ChromiumDiscoveryStatus.Found, result.Status);
        Assert.Equal(ChromiumBrowserKind.Chrome, result.Endpoint!.Browser);
        Assert.Equal(9333, result.Endpoint.Port);
        Assert.Equal(locator.ChromePortFilePath, result.Endpoint.SourceFilePath);
    }

    [Fact]
    public void Locate_Chrome_PrefersChromeWhenBothExist()
    {
        WritePortFile("Microsoft", "Edge", 9222);
        WritePortFile("Google", "Chrome", 9333);
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Chrome);

        Assert.Equal(ChromiumBrowserKind.Chrome, result.Endpoint!.Browser);
        Assert.Equal(9333, result.Endpoint.Port);
    }

    [Fact]
    public void Locate_Chrome_FallsBackToEdgeWhenChromeMissing()
    {
        WritePortFile("Microsoft", "Edge", 9222);
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Chrome);

        Assert.Equal(ChromiumDiscoveryStatus.Found, result.Status);
        Assert.Equal(ChromiumBrowserKind.Edge, result.Endpoint!.Browser);
        Assert.Equal(9222, result.Endpoint.Port);
    }

    [Fact]
    public void Locate_WhenNoPortFile_ReturnsMissingWithEdgeHint()
    {
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Edge);

        Assert.Equal(ChromiumDiscoveryStatus.PortFileMissing, result.Status);
        Assert.Null(result.Endpoint);
        Assert.Contains("edge://inspect/#remote-debugging", result.Message);
        Assert.Equal(2, result.CheckedPaths.Count);
        Assert.Equal(new[] { locator.EdgePortFilePath, locator.ChromePortFilePath }, result.CheckedPaths);
    }

    [Fact]
    public void Locate_Chrome_WhenNoPortFile_MentionsChromeRemoteDebuggingPage()
    {
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Chrome);

        Assert.Equal(ChromiumDiscoveryStatus.PortFileMissing, result.Status);
        Assert.Contains("chrome://inspect/#remote-debugging", result.Message);
    }

    [Fact]
    public void Locate_WhenPortFileMalformed_ReturnsInvalidWithPath()
    {
        string path = WritePortFile("Microsoft", "Edge", raw: "not-a-port\n/devtools/browser/whatever");
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Edge);

        Assert.Equal(ChromiumDiscoveryStatus.InvalidPortFile, result.Status);
        Assert.Null(result.Endpoint);
        Assert.Contains(path, result.Message);
    }

    [Fact]
    public void Locate_WhenPortFileTooLarge_ReturnsInvalid()
    {
        WritePortFile("Microsoft", "Edge", raw: new string('9', DevToolsActivePortParser.MaxFileBytes + 1));
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Edge);

        Assert.Equal(ChromiumDiscoveryStatus.InvalidPortFile, result.Status);
        Assert.Contains("格式无效", result.Message);
    }

    [Fact]
    public void Locate_WhenPortFileEmpty_ReturnsInvalid()
    {
        WritePortFile("Microsoft", "Edge", raw: string.Empty);
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Edge);

        Assert.Equal(ChromiumDiscoveryStatus.InvalidPortFile, result.Status);
        Assert.Contains("为空", result.Message);
    }

    [Fact]
    public void Locate_Edge_WhenEdgeMalformedButChromeValid_FallsBackToChrome()
    {
        WritePortFile("Microsoft", "Edge", raw: "oops");
        WritePortFile("Google", "Chrome", 9333);
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Edge);

        Assert.Equal(ChromiumDiscoveryStatus.Found, result.Status);
        Assert.Equal(ChromiumBrowserKind.Chrome, result.Endpoint!.Browser);
    }

    [Fact]
    public void Locate_WhenPortFileLocked_ReturnsUnreadable()
    {
        string path = WritePortFile("Microsoft", "Edge", 9222);
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            result = locator.Locate(ChromiumBrowserKind.Edge);
        }

        Assert.Equal(ChromiumDiscoveryStatus.PortFileUnreadable, result.Status);
        Assert.Null(result.Endpoint);
        Assert.Contains("无法读取", result.Message);
    }

    [Fact]
    public void Locate_Custom_WithUserDataDirectory()
    {
        string userData = Path.Combine(_localAppData, "Portable", "User Data");
        Directory.CreateDirectory(userData);
        string path = Path.Combine(userData, ChromiumBrowserLocator.PortFileName);
        File.WriteAllText(path, BuildPortFile(9444));
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Custom, userData);

        Assert.Equal(ChromiumDiscoveryStatus.Found, result.Status);
        Assert.Equal(ChromiumBrowserKind.Custom, result.Endpoint!.Browser);
        Assert.Equal(9444, result.Endpoint.Port);
        Assert.Equal(path, result.Endpoint.SourceFilePath);
        Assert.Equal(new[] { path }, result.CheckedPaths);
    }

    [Fact]
    public void Locate_Custom_WithDirectPortFilePath()
    {
        string userData = Path.Combine(_localAppData, "Portable", "User Data");
        Directory.CreateDirectory(userData);
        string path = Path.Combine(userData, ChromiumBrowserLocator.PortFileName);
        File.WriteAllText(path, BuildPortFile(9555));
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Custom, path);

        Assert.Equal(ChromiumDiscoveryStatus.Found, result.Status);
        Assert.Equal(9555, result.Endpoint!.Port);
        Assert.Equal(path, result.Endpoint.SourceFilePath);
    }

    [Fact]
    public void Locate_Custom_DoesNotFallBackToEdgeOrChrome()
    {
        WritePortFile("Microsoft", "Edge", 9222);
        WritePortFile("Google", "Chrome", 9333);
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(
            ChromiumBrowserKind.Custom,
            Path.Combine(_localAppData, "Portable", "User Data"));

        Assert.Equal(ChromiumDiscoveryStatus.CustomDirectoryUnavailable, result.Status);
        Assert.Null(result.Endpoint);
        Assert.Contains("自定义路径不存在", result.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Locate_Custom_WhenDirectoryNotConfigured_ReturnsHint(string? userDataDirectory)
    {
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Custom, userDataDirectory);

        Assert.Equal(ChromiumDiscoveryStatus.CustomDirectoryUnavailable, result.Status);
        Assert.Contains("未填写", result.Message);
    }

    [Fact]
    public void Locate_Custom_WhenPortFileMissing_ReturnsHint()
    {
        string userData = Path.Combine(_localAppData, "Portable", "User Data");
        Directory.CreateDirectory(userData);
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Custom, userData);

        Assert.Equal(ChromiumDiscoveryStatus.CustomDirectoryUnavailable, result.Status);
        Assert.Contains("未找到", result.Message);
        Assert.Contains(ChromiumBrowserLocator.PortFileName, result.Message);
    }

    [Fact]
    public void Locate_Custom_WhenPortFileMalformed_ReturnsInvalid()
    {
        string userData = Path.Combine(_localAppData, "Portable", "User Data");
        Directory.CreateDirectory(userData);
        string path = Path.Combine(userData, ChromiumBrowserLocator.PortFileName);
        File.WriteAllText(path, "9222\n/devtools/browser/not-a-uuid");
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Custom, userData);

        Assert.Equal(ChromiumDiscoveryStatus.InvalidPortFile, result.Status);
        Assert.Contains(path, result.Message);
    }

    [Fact]
    public void Locate_Custom_WhenPortFileEmpty_ReturnsInvalid()
    {
        string portFilePath = WriteCustomPortFile(string.Empty);
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Custom, Path.GetDirectoryName(portFilePath));

        Assert.Equal(ChromiumDiscoveryStatus.InvalidPortFile, result.Status);
        Assert.Contains("为空", result.Message);
    }

    [Fact]
    public void Locate_Custom_WhenPortFileTooLarge_ReturnsInvalid()
    {
        string portFilePath = WriteCustomPortFile(new string('9', DevToolsActivePortParser.MaxFileBytes + 1));
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Custom, Path.GetDirectoryName(portFilePath));

        Assert.Equal(ChromiumDiscoveryStatus.InvalidPortFile, result.Status);
        Assert.Contains("过大", result.Message);
    }

    [Fact]
    public void Locate_Custom_WhenPathPointsToOtherFile_ReturnsHint()
    {
        string other = Path.Combine(_localAppData, "notes.txt");
        Directory.CreateDirectory(_localAppData);
        File.WriteAllText(other, BuildPortFile(9222));
        var locator = new ChromiumBrowserLocator(_localAppData);

        ChromiumDiscoveryResult result = locator.Locate(ChromiumBrowserKind.Custom, other);

        Assert.Equal(ChromiumDiscoveryStatus.CustomDirectoryUnavailable, result.Status);
        Assert.Contains("不是", result.Message);
    }

    [Fact]
    public void Constructor_DefaultsToUserLocalAppData()
    {
        var locator = new ChromiumBrowserLocator();

        Assert.Equal(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            locator.LocalAppDataDirectory);
    }

    /// <summary>写出一个浏览器默认目录下的端口文件，返回文件路径。</summary>
    /// <param name="vendor">厂商目录名，例如 <c>Microsoft</c>。</param>
    /// <param name="product">产品目录名，例如 <c>Edge</c>。</param>
    /// <param name="port">端口号，仅在未提供 <paramref name="raw"/> 时使用。</param>
    /// <param name="raw">直接写入的文本，优先于 <paramref name="port"/>。</param>
    private string WritePortFile(string vendor, string product, int port = 0, string? raw = null)
    {
        string directory = Path.Combine(_localAppData, vendor, product, "User Data");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, ChromiumBrowserLocator.PortFileName);
        File.WriteAllText(path, raw ?? BuildPortFile(port));
        return path;
    }

    /// <summary>拼出标准两行内容。</summary>
    /// <param name="port">端口号。</param>
    private static string BuildPortFile(int port)
    {
        return $"{port}\r\n/devtools/browser/{Identifier}\r\n";
    }

    /// <summary>在临时目录下写一个自定义浏览器的端口文件，返回文件路径。</summary>
    /// <param name="content">文件内容。</param>
    private string WriteCustomPortFile(string content)
    {
        string directory = Path.Combine(_localAppData, "Portable", "User Data");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, ChromiumBrowserLocator.PortFileName);
        File.WriteAllText(path, content);
        return path;
    }
}
