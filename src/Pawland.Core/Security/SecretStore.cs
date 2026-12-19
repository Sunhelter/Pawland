using System.Text;
using Pawland.Core.Capsules;

namespace Pawland.Core.Security;

/// <summary>
/// 凭据加密存储契约
/// </summary>
public interface ISecretStore
{
    /// <summary>
    /// 读取指定槽位明文凭据
    /// </summary>
    byte[]? Read(string slot);

    /// <summary>
    /// 加密并保存凭据字节
    /// </summary>
    void Write(string slot, byte[] value);

    bool Delete(string slot);
}

/// <summary>
/// 凭据槽位名与约束
/// </summary>
public static class SecretSlots
{
    public const int MaxLength = 64;

    public const string QWeatherKey = "qweather-key";
    public const string OpenCodeGoApiKey = "opencode-go-api-key";
    public const string UserscriptBridgeToken = "userscript.bridge.token";

    /// <summary>
    /// 按账号标识解析 OpenCode Go 凭据槽位
    /// </summary>
    public static string OpenCodeGoApiKeyFor(string? accountId)
    {
        string normalized = QuotaEntryKey.NormalizeAccountId(accountId);
        if (string.Equals(normalized, QuotaEntryKey.DefaultAccountId, StringComparison.Ordinal))
        {
            return OpenCodeGoApiKey;
        }

        string slot = string.Concat(OpenCodeGoApiKey, ".", normalized);
        EnsureValid(slot, nameof(accountId));
        return slot;
    }

    public static bool IsValid(string? slot)
    {
        if (string.IsNullOrWhiteSpace(slot) || slot.Length > MaxLength)
        {
            return false;
        }

        // 拒绝首尾点号及连续两点，避免在 Windows 上被静默归一化或触发路径语义变化。
        if (slot[0] == '.' || slot[^1] == '.' || slot.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        return slot.All(static character =>
            character is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_' or '.');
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

/// <summary>
/// 凭据 UTF-8 读写扩展
/// </summary>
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
