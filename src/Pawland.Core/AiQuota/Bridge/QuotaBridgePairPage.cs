using System.Net;

namespace Pawland.Core.AiQuota.Bridge;

/// <summary>
/// <c>GET /pair</c> 返回的自包含中文引导页（ADR-0008）。整页不引用任何外部资源，
/// 只把配对码当纯文本展示，篡改猴脚本从地址栏读取同一个 <c>code</c>。
/// </summary>
/// <remarks>
/// 配对码来自 query，属于不受信任的输入：一律经 <see cref="WebUtility.HtmlEncode"/> 转义后再拼进 HTML，
/// 不允许直接插入模板；页面本身也不含任何内联脚本，配合 <c>default-src 'none'</c> 的 CSP，
/// 即便将来有人改写模板也拿不到可执行的注入面。
/// </remarks>
internal static class QuotaBridgePairPage
{
    /// <summary>构造配对页 HTML。</summary>
    /// <param name="code">已截断的配对码原文，未转义。</param>
    /// <param name="hasCode">地址里是否带了 <c>code</c> 参数。</param>
    /// <param name="active">这个配对码此刻是否仍然有效。</param>
    /// <returns>完整的 HTML 文本。</returns>
    public static string Build(string code, bool hasCode, bool active)
    {
        string state = !hasCode
            ? """
              <p class="state">没有收到配对码。请回到 Pawland 设置页，点击「一键配对脚本」重新打开本页。</p>
              """
            : active
                ? """
                  <p class="state ok">配对码有效，篡改猴脚本会自动读取并完成配对，无需手动输入。</p>
                  """
                : """
                  <p class="state bad">这个配对码已经失效（超过 2 分钟或已被使用）。请回到 Pawland 设置页重新生成。</p>
                  """;

        string codeBlock = hasCode
            ? $"""<p class="code">{WebUtility.HtmlEncode(code)}</p>"""
            : """<p class="code empty">—</p>""";

        return $$"""
                 <!DOCTYPE html>
                 <html lang="zh-CN">
                 <head>
                 <meta charset="utf-8">
                 <meta name="viewport" content="width=device-width, initial-scale=1">
                 <title>Pawland 额度同步 · 配对</title>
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
                     width: 100%; max-width: 560px; padding: 28px 28px 24px;
                     background: #1b1b21; border: 1px solid #2c2c35; border-radius: 14px;
                   }
                   h1 { margin: 0 0 6px; font-size: 22px; font-weight: 600; }
                   .lead { margin: 0 0 22px; color: #b9b9c6; font-size: 14px; line-height: 1.6; }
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
                   h2 { margin: 26px 0 10px; font-size: 14px; font-weight: 600; color: #d8d8e2; }
                   ol { margin: 0; padding-left: 20px; color: #b9b9c6; font-size: 13px; line-height: 1.9; }
                   .code-inline { font-family: "Cascadia Mono", Consolas, monospace; font-size: 12px; color: #9cdcfe; }
                   .note { margin: 22px 0 0; padding-top: 14px; border-top: 1px solid #2c2c35; font-size: 12px; line-height: 1.7; color: #8f8f9e; }
                 </style>
                 </head>
                 <body>
                 <main>
                   <h1>Pawland 额度同步</h1>
                   <p class="lead">用浏览器里的篡改猴脚本，把已登录站点的 AI 额度直接推送给 Pawland 灵动岛。Cookie 与会话不离开浏览器，这里只收配对码。</p>
                   <p class="label">配对码</p>
                   {{codeBlock}}
                   {{state}}
                   <h2>接下来怎么做</h2>
                   <ol>
                     <li>在浏览器里安装 Tampermonkey、Violentmonkey 或 ScriptCat。</li>
                     <li>安装 Pawland 额度同步脚本。</li>
                     <li>保持本页打开，脚本会读取配对码并完成配对。</li>
                     <li>打开任意一个已登录的 AI 站点页面，脚本自动同步一次额度。</li>
                     <li>想不开 AI 页面也能同步？点浏览器右上角篡改猴图标 → 点『管理面板』→ 点进『Pawland 额度同步桥接』→ 切到脚本编辑器顶部的『设置』页签 → 在『包括/排除 → 用户匹配』里添加常开网页（如 <span class="code-inline">https://www.bilibili.com/*</span>）；在已支持的网页上也可点篡改猴图标后展开脚本右侧箭头 → 点『编辑』直接进入。</li>
                   </ol>
                   <p class="note">本服务只监听本机回环地址 127.0.0.1，其他设备与普通网页都访问不到；配对令牌经 Windows 本地加密保存，不写入配置文件，也不出现在任何日志里。脚本只读取额度接口的原始响应，不读取聊天内容、不修改页面。</p>
                 </main>
                 </body>
                 </html>
                 """;
    }
}
