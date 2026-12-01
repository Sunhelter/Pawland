namespace Pawland.Core.Security;

/// <summary>
/// 按逻辑槽位键读写敏感凭据的存储契约（ADR-0007）。实现负责加密，
/// 调用方只处理明文字节，不关心密文格式与落盘细节。
/// </summary>
/// <remarks>
/// <para>槽位名必须满足 <see cref="SecretSlots.IsValid"/> 的约束；实现遇到非法槽位时应抛
/// <see cref="ArgumentException"/>，而不是静默丢弃写入。</para>
/// <para>实现不得把凭据写进 <c>settings.json</c>：Windows 上对应的是 DPAPI 加密的
/// <c>%APPDATA%\Pawland\credentials</c>，见 ADR-0007。</para>
/// </remarks>
public interface ISecretStore
{
    /// <summary>读取槽位内容。</summary>
    /// <param name="slot">逻辑槽位键，通常取自 <see cref="SecretSlots"/>。</param>
    /// <returns>明文字节；槽位不存在或密文无法解密时返回 <see langword="null"/>，不抛异常。</returns>
    byte[]? Read(string slot);

    /// <summary>写入或覆盖一个槽位。</summary>
    /// <param name="slot">逻辑槽位键，通常取自 <see cref="SecretSlots"/>。</param>
    /// <param name="value">待加密保存的明文字节，写入时应复制而不是持有调用方的数组。</param>
    void Write(string slot, byte[] value);

    /// <summary>删除一个槽位。</summary>
    /// <param name="slot">逻辑槽位键，通常取自 <see cref="SecretSlots"/>。</param>
    /// <returns>确实删除了内容时为 <see langword="true"/>；槽位本就不存在时返回 <see langword="false"/>。</returns>
    bool Delete(string slot);
}
