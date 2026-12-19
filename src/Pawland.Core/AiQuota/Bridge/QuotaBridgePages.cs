using System.Globalization;
using System.Net;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// 桥接服务内置引导页
/// </summary>
internal static class QuotaBridgePages
{
    public const string InstallUrl = "https://greasyfork.org/zh-CN/scripts/608986";

    private static int DefaultPort => Settings.AiQuotaSettings.DefaultBridgePort;

    // 两页共用的文档骨架与版式，各页只补充自身特有的规则。
    private const string BaseCss = """
        :root { color-scheme: dark light; }
        * { box-sizing: border-box; }
        body {
          margin: 0; padding: 48px 20px; min-height: 100vh;
          font-family: "Segoe UI Variable Text", "Segoe UI", "Microsoft YaHei UI", sans-serif;
          background: #101014; color: #f3f3f7;
          display: flex; justify-content: center; align-items: flex-start;
        }
        main {
          width: 100%; padding: 28px 28px 24px;
          background: #1b1b21; border: 1px solid #2c2c35; border-radius: 14px;
        }
        h1 { margin: 0 0 6px; font-size: 22px; font-weight: 600; }
        .lead { margin: 0 0 22px; color: #b9b9c6; font-size: 14px; line-height: 1.6; }
        h2 { margin: 26px 0 10px; font-size: 14px; font-weight: 600; color: #d8d8e2; }
        ol { margin: 0; padding-left: 20px; color: #b9b9c6; font-size: 13px; line-height: 1.9; }
        .code-inline { font-family: "Cascadia Mono", Consolas, monospace; font-size: 12px; color: #9cdcfe; }
        .note { margin: 22px 0 0; padding-top: 14px; border-top: 1px solid #2c2c35; font-size: 12px; line-height: 1.7; color: #8f8f9e; }
        """;

    private const string PairCss = """
        main { max-width: 560px; }
        .label { margin: 0 0 8px; font-size: 12px; letter-spacing: 0.08em; color: #8f8f9e; }
        .code {
          margin: 0; padding: 14px 16px; border-radius: 10px; background: #111116;
          border: 1px solid #33333f; font-family: "Cascadia Mono", Consolas, monospace;
          font-size: 17px; line-height: 1.4; word-break: break-all; user-select: all; color: #9cdcfe;
        }
        .code.empty { color: #6a6a78; }
        .state { margin: 12px 0 0; font-size: 13px; line-height: 1.6; color: #b9b9c6; }
        .state.ok { color: #7ddc9a; }
        .state.bad { color: #ffb4a8; }
        """;

    private const string SettingsCss = """
        main { max-width: 620px; }
        .state {
          margin: 0 0 20px; padding: 12px 14px; border-radius: 10px;
          background: #111116; border: 1px solid #33333f;
          font-size: 13px; line-height: 1.7; color: #b9b9c6;
        }
        p { margin: 0 0 12px; color: #b9b9c6; font-size: 13px; line-height: 1.8; }
        a { color: #7cb8ff; }
        """;

    // 配对码来自 query，属不受信任输入，一律经 HtmlEncode 转义后再拼接。
    public static string BuildPair(string code, bool hasCode, bool active)
    {
        string state = !hasCode
            ? """<p class="state">未收到配对码。请返回 Pawland 设置页「模型用量」，点击「一键配对」重新打开本页。</p>"""
            : active
                ? """<p class="state ok">配对码有效，浏览器同步扩展（推荐）或篡改猴脚本会自动读取并完成配对，无需手动输入。</p>"""
                : """<p class="state bad">配对码已失效（超过 2 分钟或已被使用）。请返回 Pawland 设置页重新生成。</p>""";

        string codeBlock = hasCode
            ? $"""<p class="code">{WebUtility.HtmlEncode(code)}</p>"""
            : """<p class="code empty">—</p>""";

        string main = $$"""
            <main>
              <h1>Pawland 额度同步</h1>
              <p class="lead">通过浏览器同步扩展（推荐）或篡改猴脚本在浏览器内读取已登录站点的模型用量并推送至 Pawland 灵动岛。Cookie 与会话令牌仅保留在浏览器中，本页仅用于完成配对。</p>
              <p class="label">配对码</p>
              {{codeBlock}}
              {{state}}
              <h2>使用步骤</h2>
              <ol>
                <li>推荐方式：在浏览器中安装「Pawland 额度同步」扩展（支持 0 标签页后台常驻同步），保持本页打开即可自动读取配对码完成配对。</li>
                <li>备选方式：在浏览器中安装 Tampermonkey、Violentmonkey 或 ScriptCat 扩展，再安装「Pawland 额度同步桥接」篡改猴脚本。</li>
                <li>保持本页打开，浏览器同步扩展或篡改猴脚本将自动读取配对码并完成配对。</li>
                <li>配对完成后打开扩展弹窗，或访问任意已登录的受支持 AI 站点页面，即可自动触发首次同步。</li>
                <li>使用篡改猴脚本时，如需在未打开 AI 站点时保持后台定时同步，可点击浏览器右上角篡改猴图标，进入「管理面板」→「Pawland 额度同步桥接」→「设置」页签，在「包括/排除 → 用户匹配」中添加常用网址（如 <span class="code-inline">https://www.bilibili.com/*</span>）；在已支持的页面上也可展开脚本右侧箭头并点击「编辑」直接进入。</li>
              </ol>
              <p class="note">本服务仅监听本机回环地址 127.0.0.1，其他设备与外部网页无法访问；配对令牌经 Windows 本地加密保存，不写入配置文件，也不记录于日志。扩展与脚本仅读取额度接口的原始响应，不读取聊天内容，不修改页面内容。</p>
            </main>
            """;

        return Shell("Pawland 额度同步 · 配对", PairCss, main);
    }

    // 页面唯一的动态值是监听端口（整数，按不变文化格式化）。
    public static string BuildSettings(int port)
    {
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), port, "端口必须在 1 到 65535 之间。");
        }

        string portText = port.ToString(CultureInfo.InvariantCulture);
        string settingsMatch = string.Concat("http://127.0.0.1:", portText, "/settings*");
        string matchHint = port == DefaultPort
            ? "脚本默认已匹配以下地址；扩展或脚本完成安装与配对后，本页将自动切换为浏览器账号配置页。"
            : "修改端口后，需在篡改猴脚本的用户匹配规则中添加以下地址，否则本页不会被接管。";

        string main = $$"""
            <main id="pawland-settings-root" data-port="{{portText}}">
              <h1>Pawland 额度同步 · 浏览器账号配置</h1>
              <p class="lead">本页由本机 Pawland 服务提供。安装并配对「浏览器同步扩展（推荐）」或「篡改猴脚本」后，将自动接管本页用于添加和管理浏览器账号；两者同时启用时由扩展优先接管。</p>
              <p class="state">正在等待扩展或脚本接管…若页面持续停留在此状态，请检查是否已安装并启用「Pawland 额度同步」扩展或篡改猴脚本、是否已完成配对，以及当前端口是否已匹配。</p>
              <h2>安装与配对</h2>
              <ol>
                <li>推荐方式：安装「Pawland 额度同步」浏览器同步扩展，支持 0 标签页后台常驻同步，并在配对后自动接管本页管理浏览器账号。</li>
                <li>备选方式：在浏览器中安装 Tampermonkey、Violentmonkey 或 ScriptCat 扩展，再安装 <a href="{{InstallUrl}}" rel="noreferrer noopener" target="_blank">Pawland 额度同步桥接</a>。</li>
                <li>返回 Pawland 设置页「模型用量」，点击「一键配对」完成配对。</li>
                <li>配对完成后刷新或重新打开本页，即可添加和管理浏览器账号、调整轮询间隔并手动触发同步。</li>
              </ol>
              <h2>添加用户匹配规则</h2>
              <p>{{matchHint}}</p>
              <p class="code-inline">{{settingsMatch}}</p>
              <p>操作路径：点击浏览器右上角篡改猴图标，进入「管理面板」→「Pawland 额度同步桥接」→「设置」页签，在「包括/排除 → 用户匹配」中添加上述地址或常用网址（如 <span class="code-inline">https://www.bilibili.com/*</span>）；在已支持的页面上也可展开脚本右侧箭头并点击「编辑」直接进入。</p>
              <p class="note">本服务仅监听本机回环地址 127.0.0.1，其他设备与外部网页无法访问；本页不包含任何账号、额度、日志或令牌数据，配对令牌经 Windows 本地加密保存。</p>
            </main>
            """;

        return Shell("Pawland 额度同步 · 浏览器账号配置", SettingsCss, main);
    }

    private static string Shell(string title, string css, string main) => $$"""
        <!DOCTYPE html>
        <html lang="zh-CN">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{title}}</title>
        <style>
        {{BaseCss}}
        {{css}}
        </style>
        </head>
        <body>
        {{main}}
        </body>
        </html>
        """;
}
