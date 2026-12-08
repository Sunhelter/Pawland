using System.Text;

namespace Pawland.Core.Security;

/// <summary>
/// 按逻辑槽位键读写敏感凭据的存储契约（ADR-0007）。实现负责加密保护，
/// 槽位名须满足 <see cref="SecretSlots.IsValid"/>，非法槽位应抛出 <see cref="ArgumentException"/>。
/// </summary>
public interface ISecretStore
{
    /// <summary>读取指定槽位的明文凭据字节；不存在或无法解密时返回 <see langword="null"/>。</summary>
    byte[]? Read(string slot);

    /// <summary>加密并保存指定槽位的明文凭据字节（实现应复制数组而非持有引用）。</summary>
    void Write(string slot, byte[] value);

    bool Delete(string slot);
}

/// <summary>
/// 凭据槽位命名约束与标准槽位常量。槽位名可能作为文件名使用，
/// 因此禁止 <c>.</c> / <c>..</c>、首尾点号及连续两点，防止路径语义变化或目录穿越。
/// </summary>
public static class SecretSlots
{
    public const int MaxLength = 64;

    /// <summary>和风天气 API Key（ADR-0007）。</summary>
    public const string QWeatherKey = "qweather-key";

    /// <summary>OpenCode Go 个人 API Key（ADR-0007）。</summary>
    public const string OpenCodeGoApiKey = "opencode-go-api-key";

    /// <summary>篡改猴脚本与本地回环桥接服务之间的配对令牌（ADR-0008）。</summary>
    public const string UserscriptBridgeToken = "userscript.bridge.token";

    public static bool IsValid(string? slot)
    {
        if (string.IsNullOrWhiteSpace(slot) || slot.Length > MaxLength)
        {
            return false;
        }

        // 拒绝 "." / ".." 与首尾点号，避免在 Windows 上被静默归一化为其他路径。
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

/// <summary>按 UTF-8 字符串读写凭据的扩展方法。</summary>
public static class SecretStoreExtensions
{
    public static string? ReadString(this ISecretStore store, string slot)
    {
        ArgumentNullException.ThrowIfNull(store);

        byte[]? value = store.Read(slot);
        return value is null ? null : Encoding.UTF8.GetString(value);
    }

    public static void WriteString(this ISecretStore store, string slot, string value)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(value);

        store.Write(slot, Encoding.UTF8.GetBytes(value));
    }
}
