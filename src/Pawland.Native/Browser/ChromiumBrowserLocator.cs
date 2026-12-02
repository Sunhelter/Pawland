using System.Text;
using Pawland.Core.Settings;

namespace Pawland.Native.Browser;

/// <summary>
/// 定位已开启远程调试的 Chromium 浏览器的 <c>DevToolsActivePort</c> 文件（ADR-0007）。
/// 只做只读文件探测：不启动、不关闭浏览器进程，也不注入任何代码。
/// </summary>
/// <remarks>
/// 探测顺序按 <see cref="ChromiumBrowserKind"/> 决定：<see cref="ChromiumBrowserKind.Edge"/> 默认优先，
/// 找不到再回退到 Chrome，反之亦然；<see cref="ChromiumBrowserKind.Custom"/> 只认用户填写的目录，
/// 不可用时返回明确提示而不是偷偷连到别的浏览器。
/// </remarks>
public sealed class ChromiumBrowserLocator
{
    /// <summary>Chromium 在 <c>User Data</c> 目录下写出的端口文件名。</summary>
    public const string PortFileName = "DevToolsActivePort";

    /// <summary>浏览器用户数据目录名（<c>%LOCALAPPDATA%\{厂商}\{产品}\User Data</c>）。</summary>
    private const string UserDataFolderName = "User Data";

    private readonly string _localAppData;

    /// <summary>
    /// 创建定位器。
    /// </summary>
    /// <param name="localAppData">
    /// 模拟的 <c>%LOCALAPPDATA%</c> 目录；传 <see langword="null"/> 或空白时使用
    /// <see cref="Environment.SpecialFolder.LocalApplicationData"/>，测试可注入临时目录。
    /// </param>
    public ChromiumBrowserLocator(string? localAppData = null)
    {
        _localAppData = string.IsNullOrWhiteSpace(localAppData)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : Path.GetFullPath(localAppData);
    }

    /// <summary>本实例使用的 <c>%LOCALAPPDATA%</c> 目录。</summary>
    public string LocalAppDataDirectory => _localAppData;

    /// <summary>Microsoft Edge 默认用户数据目录下的端口文件路径。</summary>
    public string EdgePortFilePath => Path.Combine(_localAppData, "Microsoft", "Edge", UserDataFolderName, PortFileName);

    /// <summary>Google Chrome 默认用户数据目录下的端口文件路径。</summary>
    public string ChromePortFilePath => Path.Combine(_localAppData, "Google", "Chrome", UserDataFolderName, PortFileName);

    /// <summary>
    /// 按浏览器类型探测可用的远程调试端点。
    /// </summary>
    /// <param name="browser">优先探测的浏览器类型。</param>
    /// <param name="userDataDirectory">
    /// 自定义 Chromium 用户数据目录；既可以指向 <c>User Data</c> 目录，也可以直接指向
    /// <c>DevToolsActivePort</c> 文件。仅在 <see cref="ChromiumBrowserKind.Custom"/> 时使用。
    /// </param>
    /// <returns>探测结果；未找到时 <see cref="ChromiumDiscoveryResult.Endpoint"/> 为 <see langword="null"/>。</returns>
    public ChromiumDiscoveryResult Locate(ChromiumBrowserKind browser, string? userDataDirectory = null)
    {
        if (browser == ChromiumBrowserKind.Custom)
        {
            return LocateCustom(userDataDirectory);
        }

        var candidates = new (ChromiumBrowserKind Kind, string Path)[2];
        if (browser == ChromiumBrowserKind.Chrome)
        {
            candidates[0] = (ChromiumBrowserKind.Chrome, ChromePortFilePath);
            candidates[1] = (ChromiumBrowserKind.Edge, EdgePortFilePath);
        }
        else
        {
            candidates[0] = (ChromiumBrowserKind.Edge, EdgePortFilePath);
            candidates[1] = (ChromiumBrowserKind.Chrome, ChromePortFilePath);
        }

        var checkedPaths = new List<string>(candidates.Length);
        string? invalidPath = null;
        string? invalidReason = null;
        string? unreadablePath = null;

        foreach ((ChromiumBrowserKind kind, string path) in candidates)
        {
            checkedPaths.Add(path);

            if (!File.Exists(path))
            {
                continue;
            }

            PortFileReadStatus readStatus = TryReadPortFile(path, out string? content);
            if (readStatus == PortFileReadStatus.Missing)
            {
                continue;
            }

            if (readStatus == PortFileReadStatus.Unreadable)
            {
                unreadablePath ??= path;
                continue;
            }

            if (readStatus == PortFileReadStatus.Empty)
            {
                invalidPath ??= path;
                invalidReason ??= "文件内容为空";
                continue;
            }

            if (readStatus == PortFileReadStatus.TooLarge)
            {
                invalidPath ??= path;
                invalidReason ??= $"文件超过 {DevToolsActivePortParser.MaxFileBytes} 字节上限";
                continue;
            }

            if (!DevToolsActivePortParser.TryParse(content, out int port, out string webSocketPath))
            {
                invalidPath ??= path;
                invalidReason ??= "内容不是标准的两行格式（端口 + /devtools/browser/<UUID>）";
                continue;
            }

            var endpoint = new ChromiumDebugEndpoint(kind, port, webSocketPath, path);
            return ChromiumDiscoveryResult.Found(endpoint, [.. checkedPaths]);
        }

        // 内容明确无效比「暂时读不到」更能指导用户操作，优先报告前者。
        if (invalidPath is not null)
        {
            return ChromiumDiscoveryResult.InvalidPortFile(
                $"远程调试端口文件格式无效：{invalidPath}（{invalidReason}）。请重新开启浏览器远程调试后重试。",
                [.. checkedPaths]);
        }

        if (unreadablePath is not null)
        {
            return ChromiumDiscoveryResult.PortFileUnreadable(
                $"远程调试端口文件被其他进程独占或权限不足，无法读取：{unreadablePath}。请关闭占用该文件的程序后重试。",
                [.. checkedPaths]);
        }

        return ChromiumDiscoveryResult.PortFileMissing(
            BuildMissingMessage(browser),
            [.. checkedPaths]);
    }

    /// <summary>探测用户指定的自定义 Chromium 目录，不回退到 Edge / Chrome。</summary>
    /// <param name="userDataDirectory">用户填写的目录或端口文件路径。</param>
    private static ChromiumDiscoveryResult LocateCustom(string? userDataDirectory)
    {
        if (string.IsNullOrWhiteSpace(userDataDirectory))
        {
            return ChromiumDiscoveryResult.CustomDirectoryUnavailable(
                "未填写自定义 Chromium 用户数据目录。请填写浏览器的「User Data」目录，或直接填写 DevToolsActivePort 文件路径。",
                []);
        }

        string input = userDataDirectory.Trim();
        string? portFilePath;

        if (File.Exists(input))
        {
            // 直接指向端口文件时要求文件名正确，避免把任意文件当端口文件解析。
            if (!string.Equals(Path.GetFileName(input), PortFileName, StringComparison.OrdinalIgnoreCase))
            {
                return ChromiumDiscoveryResult.CustomDirectoryUnavailable(
                    $"自定义路径指向的文件不是 {PortFileName}：{input}。请改为浏览器的「User Data」目录或该端口文件本身。",
                    [input]);
            }

            portFilePath = input;
        }
        else if (Directory.Exists(input))
        {
            portFilePath = Path.Combine(input, PortFileName);
        }
        else
        {
            return ChromiumDiscoveryResult.CustomDirectoryUnavailable(
                $"自定义路径不存在：{input}。请确认它是浏览器的「User Data」目录或 DevToolsActivePort 文件。",
                [input]);
        }

        if (!File.Exists(portFilePath))
        {
            return ChromiumDiscoveryResult.CustomDirectoryUnavailable(
                $"在自定义目录中未找到 {PortFileName} 文件：{portFilePath}。请确认浏览器已开启远程调试，并保持浏览器处于运行状态。",
                [portFilePath]);
        }

        PortFileReadStatus readStatus = TryReadPortFile(portFilePath, out string? content);
        if (readStatus == PortFileReadStatus.Empty)
        {
            return ChromiumDiscoveryResult.InvalidPortFile(
                $"远程调试端口文件内容为空：{portFilePath}。请重新开启浏览器远程调试后重试。",
                [portFilePath]);
        }

        if (readStatus == PortFileReadStatus.TooLarge)
        {
            return ChromiumDiscoveryResult.InvalidPortFile(
                $"远程调试端口文件过大（超过 {DevToolsActivePortParser.MaxFileBytes} 字节）：{portFilePath}。请重新开启浏览器远程调试后重试。",
                [portFilePath]);
        }

        if (readStatus == PortFileReadStatus.Unreadable)
        {
            return ChromiumDiscoveryResult.PortFileUnreadable(
                $"远程调试端口文件被其他进程独占或权限不足，无法读取：{portFilePath}。请关闭占用该文件的程序后重试。",
                [portFilePath]);
        }

        if (readStatus == PortFileReadStatus.Missing)
        {
            return ChromiumDiscoveryResult.CustomDirectoryUnavailable(
                $"自定义目录中的 {PortFileName} 文件无法读取：{portFilePath}。请确认浏览器仍在运行，并已开启远程调试。",
                [portFilePath]);
        }

        if (!DevToolsActivePortParser.TryParse(content, out int port, out string webSocketPath))
        {
            return ChromiumDiscoveryResult.InvalidPortFile(
                $"远程调试端口文件格式无效：{portFilePath}（内容不是标准的两行格式：端口 + /devtools/browser/<UUID>）。请重新开启浏览器远程调试后重试。",
                [portFilePath]);
        }

        var endpoint = new ChromiumDebugEndpoint(ChromiumBrowserKind.Custom, port, webSocketPath, portFilePath);
        return ChromiumDiscoveryResult.Found(endpoint, [portFilePath]);
    }

    /// <summary>按用户选择的浏览器生成「未开启远程调试」的中文指引。</summary>
    /// <param name="browser">用户选择的浏览器类型。</param>
    private static string BuildMissingMessage(ChromiumBrowserKind browser)
    {
        return browser == ChromiumBrowserKind.Chrome
            ? "未找到 Google Chrome 的远程调试端口文件，也未在 Microsoft Edge 的默认目录中找到。请在 Chrome 地址栏打开 chrome://inspect/#remote-debugging 开启远程调试后重试。"
            : "未找到 Microsoft Edge 的远程调试端口文件，也未在 Google Chrome 的默认目录中找到。请在 Edge 地址栏打开 edge://inspect/#remote-debugging 开启远程调试后重试。";
    }

    /// <summary>读取端口文件内容，并把「不存在 / 为空 / 过大 / 被占用 / 可读」区分开。</summary>
    /// <param name="path">端口文件路径。</param>
    /// <param name="content">读取到的文本；不可读时为 <see langword="null"/>。</param>
    private static PortFileReadStatus TryReadPortFile(string path, out string? content)
    {
        content = null;

        try
        {
            // 共享读写 + 允许删除：浏览器更新端口文件时不会因为共享冲突而读不到，
            // 同时用打开后的 stream.Length 判断大小，避开 FileInfo 与读取之间的 TOCTOU。
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            if (stream.Length == 0)
            {
                return PortFileReadStatus.Empty;
            }

            if (stream.Length > DevToolsActivePortParser.MaxFileBytes)
            {
                return PortFileReadStatus.TooLarge;
            }

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            content = reader.ReadToEnd();
            return PortFileReadStatus.Read;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return PortFileReadStatus.Missing;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // 被其他进程独占或权限不足属于临时状态，单独报告，避免误判成「没开远程调试」。
            return PortFileReadStatus.Unreadable;
        }
    }

    /// <summary>端口文件读取结果。</summary>
    private enum PortFileReadStatus
    {
        /// <summary>文件不存在。</summary>
        Missing,

        /// <summary>文件存在但长度为 0。</summary>
        Empty,

        /// <summary>文件超过大小上限。</summary>
        TooLarge,

        /// <summary>文件存在但被独占或权限不足，本次无法读取。</summary>
        Unreadable,

        /// <summary>已读出文本。</summary>
        Read,
    }
}
