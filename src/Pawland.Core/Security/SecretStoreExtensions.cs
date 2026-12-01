using System.Text;

namespace Pawland.Core.Security;

/// <summary>把凭据按 UTF-8 字符串读写的便捷扩展，避免每个调用方重复一次编解码。</summary>
public static class SecretStoreExtensions
{
    /// <summary>按 UTF-8 读取字符串凭据。</summary>
    /// <param name="store">凭据存储。</param>
    /// <param name="slot">逻辑槽位键。</param>
    /// <returns>明文文本；槽位不存在时返回 <see langword="null"/>。</returns>
    public static string? ReadString(this ISecretStore store, string slot)
    {
        ArgumentNullException.ThrowIfNull(store);

        byte[]? value = store.Read(slot);
        return value is null ? null : Encoding.UTF8.GetString(value);
    }

    /// <summary>按 UTF-8 写入字符串凭据。</summary>
    /// <param name="store">凭据存储。</param>
    /// <param name="slot">逻辑槽位键。</param>
    /// <param name="value">明文文本，空字符串会被原样写入，读取方按空白判定为未配置。</param>
    public static void WriteString(this ISecretStore store, string slot, string value)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(value);

        store.Write(slot, Encoding.UTF8.GetBytes(value));
    }
}
