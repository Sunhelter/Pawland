using System.Globalization;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// <c>GET /settings</c> 返回的自包含中文壳页（ADR-0008 演进）。服务端只给一个稳定的挂载点与安装指引，
/// 可视化设置页由已配对的篡改猴脚本在浏览器里接管渲染。
/// </summary>
/// <remarks>
/// <para>页面本身不含任何内联脚本，配合 <c>default-src 'none'</c> 的 CSP，脚本注入面为零；
/// 服务端也无法通过它泄露数据：这里不输出账号、额度、日志、配对令牌或任何凭据，
/// 唯一的动态值是监听端口（整数，按不变文化格式化）。</para>
/// <para>脚本接管前，默认展示安装入口与「自定义端口需补用户匹配」的指引：
/// 改过非默认端口的用户打开本页时，若没有在篡改猴里补上 <c>http://127.0.0.1:&lt;port&gt;/settings*</c>，
/// 看到的就该是这段可照做的说明，而不是一片空白。</para>
/// </remarks>
internal static class QuotaBridgeSettingsPage
{
    /// <summary>篡改猴脚本的正式安装地址。</summary>
    public const string InstallUrl = "https://greasyfork.org/zh-CN/scripts/608986";

    /// <summary>默认监听端口，用于在指引里区分「默认端口」与「自定义端口」。</summary>
    private const int DefaultPort = Settings.AiQuotaSettings.DefaultBridgePort;

    /// <summary>构造设置壳页 HTML。</summary>
    /// <param name="port">当前桥接服务的监听端口，用于 <c>data-port</c> 与用户匹配指引。</param>
    /// <returns>完整的 HTML 文本。</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="port"/> 不在 1 到 65535 之间。</exception>
    public static string Build(int port)
    {
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "端口必须在 1 到 65535 之间。");
        }

        string portText = port.ToString(CultureInfo.InvariantCulture);
        string settingsMatch = string.Concat("http://127.0.0.1:", portText, "/settings*");
        string matchHint = port == DefaultPort
            ? "脚本默认已经匹配下面这个地址，装好脚本并配对后本页会自动变成设置页。"
            : "改过端口后，需要按下面的步骤在篡改猴里加上下面这个地址，否则本页不会被接管。";

        return $$"""
                 <!DOCTYPE html>
                 <html lang="zh-CN">
                 <head>
                 <meta charset="utf-8">
                 <meta name="viewport" content="width=device-width, initial-scale=1">
                 <title>Pawland 额度同步 · 脚本设置</title>
                 <style>
                   :root { color-scheme: dark light; }
                   * { box-sizing: border-box; }
                   body {
                     margin: 0; padding: 48px 20px; min-height: 100vh;
                     font-family: "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI", sans-serif;
                     background: #101014; color: #f3f3f7;
                     display: flex; justify-content: center; align-items: flex-start;
                   }
                   main {
                     width: 100%; max-width: 620px; padding: 28px 28px 24px;
                     background: #1b1b21; border: 1px solid #2c2c35; border-radius: 14px;
                   }
                   h1 { margin: 0 0 6px; font-size: 22px; font-weight: 600; }
                   .lead { margin: 0 0 22px; color: #b9b9c6; font-size: 14px; line-height: 1.6; }
                   .state {
                     margin: 0 0 20px; padding: 12px 14px; border-radius: 10px;
                     background: #111116; border: 1px solid #33333f;
                     font-size: 13px; line-height: 1.7; color: #b9b9c6;
                   }
                   h2 { margin: 26px 0 10px; font-size: 14px; font-weight: 600; color: #d8d8e2; }
                   p { margin: 0 0 12px; color: #b9b9c6; font-size: 13px; line-height: 1.8; }
                   ol { margin: 0; padding-left: 20px; color: #b9b9c6; font-size: 13px; line-height: 1.9; }
                   a { color: #7cb8ff; }
                   .code-inline { font-family: "Cascadia Mono", Consolas, monospace; font-size: 12px; color: #9cdcfe; }
                   .note { margin: 22px 0 0; padding-top: 14px; border-top: 1px solid #2c2c35; font-size: 12px; line-height: 1.7; color: #8f8f9e; }
                 </style>
                 </head>
                 <body>
                 <main id="pawland-settings-root" data-port="{{portText}}">
                   <h1>Pawland 额度同步</h1>
                   <p class="lead">这个页面由 Pawland 在本机提供，装好并配对篡改猴脚本后，脚本会把它接管成可视化设置页。</p>
                   <p class="state">正在等待篡改猴脚本接管… 如果一直停在这段文字，说明脚本还没安装、没配对，或没有匹配当前端口。</p>
                   <h2>安装与配对</h2>
                   <ol>
                     <li>在浏览器里安装 Tampermonkey、Violentmonkey 或 ScriptCat。</li>
                     <li>安装 <a href="{{InstallUrl}}" rel="noreferrer noopener" target="_blank">Pawland 额度同步脚本</a>。</li>
                     <li>回到 Pawland 设置页的「模型用量」，点「一键配对脚本」完成配对。</li>
                     <li>重新打开本页，即可在这里调整同步频率、查看各账号状态与手动触发同步。</li>
                   </ol>
                   <h2>页面没有变成设置页？</h2>
                   <p>{{matchHint}}</p>
                   <p class="code-inline">{{settingsMatch}}</p>
                   <p>怎么加：点浏览器右上角篡改猴图标 → 点『管理面板』→ 点进『Pawland 额度同步桥接』→ 切到脚本编辑器顶部的『设置』页签 → 在『包括/排除 → 用户匹配』里添加常开网页（如 <span class="code-inline">https://www.bilibili.com/*</span>）；在已支持的网页上也可点篡改猴图标后展开脚本右侧箭头 → 点『编辑』直接进入。</p>
                   <p class="note">本服务只监听本机回环地址 127.0.0.1，其他设备与普通网页都访问不到；本页不含任何账号、额度、日志或令牌数据，配对令牌经 Windows 本地加密保存。</p>
                 </main>
                 </body>
                 </html>
                 """;
    }
}
