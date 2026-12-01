namespace Pawland.Core.Security;

/// <summary>
/// 凭据槽位的命名约束与标准槽位常量。
/// </summary>
/// <remarks>
/// 槽位名会被实现用作文件名或注册表项名的一部分，因此限定为字母、数字、连字符、下划线与点，
/// 长度不超过 <see cref="MaxLength"/>。这里的常量只标识用途，不包含任何凭据内容。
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

    /// <summary>OpenCode Go 的网页会话凭据。</summary>
    public const string OpenCodeGoSession = "opencode-go-session";

    /// <summary>Antigravity Web 的网页会话凭据。</summary>
    public const string AntigravityWebSession = "antigravity-web-session";

    /// <summary>判断槽位名是否合法。</summary>
    /// <param name="slot">待校验的槽位名，可以为 <see langword="null"/>。</param>
    /// <returns>长度在 1 到 <see cref="MaxLength"/> 之间且只含安全字符时为 <see langword="true"/>。</returns>
    public static bool IsValid(string? slot)
    {
        if (string.IsNullOrWhiteSpace(slot) || slot.Length > MaxLength)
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
    /// <exception cref="ArgumentException"><paramref name="slot"/> 为空或含有不合法字符。</exception>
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
