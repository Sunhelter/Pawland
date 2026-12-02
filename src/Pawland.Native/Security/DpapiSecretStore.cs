using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Native.Interop;

namespace Pawland.Native.Security;

/// <summary>
/// 基于 Windows DPAPI（当前用户作用域）的凭据存储实现（ADR-0007）。
/// 每个槽位加密后单独落盘为 <c>&lt;sha256(槽位名)&gt;.bin</c>，不写 <c>settings.json</c>；
/// 文件名只由哈希决定，因此槽位名无论如何拼接都不会产生路径穿越。
/// </summary>
/// <remarks>
/// <para>加密与解密都带 <c>CRYPTPROTECT_UI_FORBIDDEN</c>，不会弹出交互界面；默认附带应用级熵，
/// 使其他程序即便以同一用户身份调用 DPAPI 也无法直接解开本应用的密文。</para>
/// <para>读写失败一律按「没有可用的凭据」处理：<see cref="Read"/> 返回 <see langword="null"/> 而不是抛异常，
/// 由上层决定是提示重新登录还是降级到缓存。</para>
/// </remarks>
public sealed class DpapiSecretStore : ISecretStore
{
    /// <summary>密文文件的扩展名。</summary>
    private const string CiphertextExtension = ".bin";

    /// <summary>原子落盘时使用的临时文件后缀，与目标文件同目录以保证替换是同一卷内的原子操作。</summary>
    private const string TempFileSuffix = ".tmp";

    /// <summary>密文文件大小上限，超过即视为异常文件，避免误读大文件。</summary>
    private const int MaxCiphertextBytes = 1024 * 1024;

    /// <summary>
    /// 明文信封首字节：格式版本号。DPAPI 不接受零长度的输入缓冲区，
    /// 因此空凭据在加密前会被加上这一字节，读取时校验并剥离。
    /// </summary>
    private const byte EnvelopeVersion = 1;

    /// <summary>默认应用级熵，防止同一用户下的其他进程直接解开本应用的密文。</summary>
    private static readonly byte[] DefaultEntropy = "Pawland.SecretStore.v1"u8.ToArray();

    private readonly string _directory;
    private readonly byte[] _entropy;

    /// <summary>同一实例内的读、写、删互斥，避免覆盖写入过程中被读到半成品文件。</summary>
    private readonly Lock _gate = new();

    /// <summary>
    /// 创建凭据存储。目录只在首次写入时创建，构造本身不触碰磁盘。
    /// </summary>
    /// <param name="directory">凭据目录；传 <see langword="null"/> 或空白时使用 <see cref="PawlandPaths.CredentialsDirectory"/>。</param>
    /// <param name="entropy">应用级熵；传 <see langword="null"/> 或空数组时使用内置固定盐值。</param>
    /// <exception cref="ArgumentException"><paramref name="directory"/> 不是合法路径。</exception>
    public DpapiSecretStore(string? directory = null, byte[]? entropy = null)
    {
        _directory = string.IsNullOrWhiteSpace(directory)
            ? PawlandPaths.CredentialsDirectory
            : Path.GetFullPath(directory);
        _entropy = entropy is null || entropy.Length == 0 ? DefaultEntropy : [.. entropy];
    }

    /// <summary>本实例使用的凭据目录（绝对路径）。</summary>
    public string CredentialsDirectory => _directory;

    /// <summary>读取并解密槽位内容。</summary>
    /// <param name="slot">逻辑槽位键，必须是 <see cref="SecretSlots"/> 允许的写法。</param>
    /// <returns>明文副本；文件缺失、为空、超长、被篡改或解密失败时返回 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentException"><paramref name="slot"/> 不合法。</exception>
    public byte[]? Read(string slot)
    {
        SecretSlots.EnsureValid(slot, nameof(slot));
        string path = GetFilePath(slot);

        lock (_gate)
        {
            byte[] ciphertext;
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length == 0 || file.Length > MaxCiphertextBytes)
                {
                    return null;
                }

                ciphertext = File.ReadAllBytes(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // 被其他进程占用或权限不足时保持原文件不动，只当作本次读取不可用。
                return null;
            }

            byte[]? plaintext = Unprotect(ciphertext);
            if (plaintext is null)
            {
                return null;
            }

            try
            {
                if (plaintext.Length == 0 || plaintext[0] != EnvelopeVersion)
                {
                    return null;
                }

                return plaintext[1..];
            }
            finally
            {
                // 解密得到的临时明文用后即清零，返回的切片是独立副本。
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }
    }

    /// <summary>加密并原子写入槽位，已存在时覆盖。</summary>
    /// <param name="slot">逻辑槽位键，必须是 <see cref="SecretSlots"/> 允许的写法。</param>
    /// <param name="value">明文内容，写入前会复制，调用方后续修改该数组不影响已保存的密文。</param>
    /// <exception cref="ArgumentException"><paramref name="slot"/> 不合法。</exception>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> 为 <see langword="null"/>。</exception>
    /// <exception cref="CryptographicException">DPAPI 加密失败。</exception>
    /// <exception cref="IOException">写入或替换文件失败。</exception>
    /// <exception cref="UnauthorizedAccessException">目录不可写。</exception>
    public void Write(string slot, byte[] value)
    {
        SecretSlots.EnsureValid(slot, nameof(slot));
        ArgumentNullException.ThrowIfNull(value);

        // 先复制调用方数据并在副本上加版本字节，调用方数组既不参与加密也不参与清零。
        byte[] plaintext = new byte[value.Length + 1];
        plaintext[0] = EnvelopeVersion;
        value.CopyTo(plaintext, 1);

        try
        {
            byte[] ciphertext = Protect(plaintext);
            string path = GetFilePath(slot);

            lock (_gate)
            {
                Directory.CreateDirectory(_directory);
                WriteAtomically(path, ciphertext);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>删除槽位对应的密文文件。</summary>
    /// <param name="slot">逻辑槽位键，必须是 <see cref="SecretSlots"/> 允许的写法。</param>
    /// <returns>确实删除了文件时为 <see langword="true"/>；文件不存在或删除失败时为 <see langword="false"/>。</returns>
    /// <exception cref="ArgumentException"><paramref name="slot"/> 不合法。</exception>
    public bool Delete(string slot)
    {
        SecretSlots.EnsureValid(slot, nameof(slot));
        string path = GetFilePath(slot);

        lock (_gate)
        {
            try
            {
                if (!File.Exists(path))
                {
                    return false;
                }

                File.Delete(path);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>由槽位名生成固定的密文文件路径。</summary>
    /// <param name="slot">已校验的槽位名。</param>
    private string GetFilePath(string slot)
    {
        // 槽位名只作为哈希输入，磁盘上永远只有 64 位十六进制，天然免疫路径穿越。
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(slot));
        return Path.Combine(_directory, Convert.ToHexStringLower(hash) + CiphertextExtension);
    }

    /// <summary>先把密文写入同目录临时文件并刷盘，再原子替换目标文件。</summary>
    /// <param name="path">目标密文路径。</param>
    /// <param name="ciphertext">已加密内容。</param>
    private static void WriteAtomically(string path, byte[] ciphertext)
    {
        string tempPath = path + TempFileSuffix;
        try
        {
            using (var stream = new FileStream(
                tempPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                FileOptions.WriteThrough))
            {
                stream.Write(ciphertext, 0, ciphertext.Length);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(path))
            {
                File.Replace(tempPath, path, destinationBackupFileName: null);
            }
            else
            {
                File.Move(tempPath, path);
            }
        }
        catch
        {
            // 失败时清掉半成品，避免留下损坏的临时文件。
            TryDeleteFile(tempPath);
            throw;
        }
    }

    /// <summary>尽力删除文件，失败不影响主流程。</summary>
    /// <param name="path">待删除路径。</param>
    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时文件清理失败不改变调用方的失败结论。
        }
    }

    /// <summary>调用 DPAPI 加密，返回新分配的密文数组。</summary>
    /// <param name="plaintext">带版本字节的明文。</param>
    /// <exception cref="CryptographicException">DPAPI 返回失败。</exception>
    private unsafe byte[] Protect(byte[] plaintext)
    {
        fixed (byte* plaintextPtr = plaintext)
        fixed (byte* entropyPtr = _entropy)
        {
            var input = new DATA_BLOB
            {
                cbData = (uint)plaintext.Length,
                pbData = (IntPtr)plaintextPtr,
            };
            var entropy = new DATA_BLOB
            {
                cbData = (uint)_entropy.Length,
                pbData = (IntPtr)entropyPtr,
            };

            if (!CryptoInterop.CryptProtectData(
                ref input,
                "Pawland credential",
                (IntPtr)(&entropy),
                IntPtr.Zero,
                IntPtr.Zero,
                CryptoInterop.CRYPTPROTECT_UI_FORBIDDEN,
                out DATA_BLOB output))
            {
                throw new CryptographicException(
                    "DPAPI 加密凭据失败。",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }

            try
            {
                var ciphertext = new byte[output.cbData];
                Marshal.Copy(output.pbData, ciphertext, 0, ciphertext.Length);
                return ciphertext;
            }
            finally
            {
                // CryptProtectData 用 LocalAlloc 分配输出缓冲区，必须释放，否则每次写入都泄漏。
                CryptoInterop.LocalFree(output.pbData);
            }
        }
    }

    /// <summary>调用 DPAPI 解密；任何失败都返回 <see langword="null"/>，由调用方降级处理。</summary>
    /// <param name="ciphertext">磁盘上的密文。</param>
    private unsafe byte[]? Unprotect(byte[] ciphertext)
    {
        fixed (byte* ciphertextPtr = ciphertext)
        fixed (byte* entropyPtr = _entropy)
        {
            var input = new DATA_BLOB
            {
                cbData = (uint)ciphertext.Length,
                pbData = (IntPtr)ciphertextPtr,
            };
            var entropy = new DATA_BLOB
            {
                cbData = (uint)_entropy.Length,
                pbData = (IntPtr)entropyPtr,
            };

            if (!CryptoInterop.CryptUnprotectData(
                ref input,
                IntPtr.Zero,
                (IntPtr)(&entropy),
                IntPtr.Zero,
                IntPtr.Zero,
                CryptoInterop.CRYPTPROTECT_UI_FORBIDDEN,
                out DATA_BLOB output))
            {
                // 跨用户、跨熵或密文被篡改都会走到这里，不需要区分具体错误码。
                return null;
            }

            try
            {
                var plaintext = new byte[output.cbData];
                Marshal.Copy(output.pbData, plaintext, 0, plaintext.Length);
                return plaintext;
            }
            finally
            {
                CryptoInterop.LocalFree(output.pbData);
            }
        }
    }
}
