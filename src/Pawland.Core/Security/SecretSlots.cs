namespace Pawland.Core.Security;

/// <summary>
/// 凭据槽位的命名约束与标准槽位常量。
/// </summary>
/// <remarks>
/// 槽位名会被实现用作文件名或注册表项名的一部分，因此限定为字母、数字、连字符、下划线与点，
/// 长度不超过 <see cref="MaxLength"/>，并且禁止单独的 <c>.</c> / <c>..</c>、以点开头或结尾、
/// 以及内部出现连续两点——这些写法在 Windows 上会被归一化成别的路径或触发目录穿越。
/// 这里的常量只标识用途，不包含任何凭据内容。
/// </remarks>
public static class SecretSlots
{
    /// <summary>槽位名允许的最大长度。</summary>
    public const int MaxLength = 64;

    /// <summary>和风天气 API Key（ADR-0007，自备 Key 的数据源）。</summary>
    public const string QWeatherKey = "qweather-key";

    /// <summary>Gemini Web 的网页会话凭据。</summary>
    public const string GeminiSession = "gemini-web-session";

    /// <summary>WorkBuddy 的网页会话凭据。</summary>
    public const string WorkBuddySession = "workbuddy-session";

    /// <summary>OpenCode Go 的个人 API Key（Bearer 认证，仅用于查询额度，ADR-0007）。</summary>
    public const string OpenCodeGoApiKey = "opencode-go-api-key";

    /// <summary>Antigravity Web 的网页会话凭据。</summary>
    public const string AntigravityWebSession = "antigravity-web-session";

    /// <summary>DeepSeek Web 的网页会话凭据（只读采集用量页后的缓存）。</summary>
    public const string DeepSeekWebSession = "deepseek-web-session";

    /// <summary>
    /// 油猴脚本与本地回环桥接服务之间的配对令牌（ADR-0008）。256-bit Base64Url 随机串，
    /// 只经 DPAPI 加密保存，不进 <c>settings.json</c>，任何日志与界面都不展示。
    /// </summary>
    public const string UserscriptBridgeToken = "userscript.bridge.token";

    /// <summary>判断槽位名是否合法。</summary>
    /// <param name="slot">待校验的槽位名，可以为 <see langword="null"/>。</param>
    /// <returns>长度在 1 到 <see cref="MaxLength"/> 之间且只含安全字符时为 <see langword="true"/>。</returns>
    public static bool IsValid(string? slot)
    {
        if (string.IsNullOrWhiteSpace(slot) || slot.Length > MaxLength)
        {
            return false;
        }

        // 拒绝会改变路径语义的写法："." / ".." 是目录引用，首尾的点在 Windows 上会被静默裁掉。
        if (slot is "." or ".."
            || slot[0] == '.'
            || slot[^1] == '.'
            || slot.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char character in slot)
        {
            if (character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_' or '.')
            {
                continue;
            }

            return false;
        }

        return true;
    }

    /// <summary>校验槽位名，非法时抛出 <see cref="ArgumentException"/>。</summary>
    /// <param name="slot">待校验的槽位名。</param>
    /// <param name="paramName">出现在异常信息里的参数名。</param>
    /// <exception cref="ArgumentException"><paramref name="slot"/> 为空、过长或含有不合法字符。</exception>
    public static void EnsureValid(string slot, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(slot, paramName);

        if (!IsValid(slot))
        {
            throw new ArgumentException(
                "凭据槽位名只能包含字母、数字、连字符、下划线与点，长度不超过 64。",
                paramName);
        }
    }
}
