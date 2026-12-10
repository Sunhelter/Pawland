using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Pawland.Core.Security;
using Pawland.Core.Settings;
using Pawland.Native.Interop;

namespace Pawland.Native.Security;

/// <summary>基于 Windows DPAPI（当前用户作用域）的凭据存储：每个槽位加密为 sha256(槽位名).bin，文件名只由哈希决定（ADR-0007）。</summary>
public sealed class DpapiSecretStore : ISecretStore
{
    private const string CiphertextExtension = ".bin";

    // 临时文件与目标同目录，保证替换是同一卷内的原子操作。
    private const string TempFileSuffix = ".tmp";

    // 超过该长度的文件视为异常，避免误读大文件。
    private const int MaxCiphertextBytes = 1024 * 1024;

    // 明文信封首字节，用于校验格式；DPAPI 不接受零长度输入，空凭据也靠这一字节承载。
    private const byte EnvelopeVersion = 1;

    // 应用级熵：同一用户下的其他进程即便能调用 DPAPI，也无法直接解开本应用的密文。
    private static readonly byte[] DefaultEntropy = "Pawland.SecretStore.v1"u8.ToArray();

    private readonly string _directory;
    private readonly byte[] _entropy;

    // 同一实例内的读、写、删互斥，避免覆盖写入过程中读到半成品文件。
    private readonly Lock _gate = new();

    public DpapiSecretStore(string? directory = null, byte[]? entropy = null)
    {
        _directory = string.IsNullOrWhiteSpace(directory)
            ? PawlandPaths.CredentialsDirectory
            : Path.GetFullPath(directory);
        _entropy = entropy is null || entropy.Length == 0 ? DefaultEntropy : [.. entropy];
    }

    public string CredentialsDirectory => _directory;

    // 读取失败一律按无可用凭据处理：返回 null 而不抛异常，由上层决定降级方式。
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

            // 读取侧会把超限文件判为无效，写入侧必须提前拦截，避免写入无法读回的密文。
            if (ciphertext.Length > MaxCiphertextBytes)
            {
                throw new InvalidOperationException(
                    $"凭据密文超过 {MaxCiphertextBytes} 字节上限，无法保存。");
            }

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

    private string GetFilePath(string slot)
    {
        // 槽位名只作为哈希输入，磁盘上永远是 64 位十六进制，天然免疫路径穿越。
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(slot));
        return Path.Combine(_directory, Convert.ToHexStringLower(hash) + CiphertextExtension);
    }

    private static void WriteAtomically(string path, byte[] ciphertext)
    {
        // 临时名带随机后缀：多实例或多进程同时写同一槽位时不会互相覆盖半成品，失败清理也只删自己的文件。
        string tempPath = $"{path}.{Guid.NewGuid():N}{TempFileSuffix}";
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

            // 同目录内的 MoveFileEx(REPLACE_EXISTING) 为原子替换，避免先检查后替换的竞态窗口。
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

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
                    new Win32Exception(Marshal.GetLastPInvokeError()));
            }

            try
            {
                if (output.cbData == 0 || output.pbData == IntPtr.Zero)
                {
                    throw new CryptographicException("DPAPI 加密未返回有效密文。");
                }

                byte[] ciphertext = new byte[output.cbData];
                Marshal.Copy(output.pbData, ciphertext, 0, ciphertext.Length);
                return ciphertext;
            }
            finally
            {
                if (output.pbData != IntPtr.Zero)
                {
                    // CryptProtectData 用 LocalAlloc 分配输出缓冲区，必须释放。
                    CryptoInterop.LocalFree(output.pbData);
                }
            }
        }
    }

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
                // 跨用户、跨熵或密文被篡改都会进入这个分支，无需区分具体错误码。
                return null;
            }

            try
            {
                // 空输出视为无法解密，避免 Marshal.Copy 抛异常破坏 Read 的返回 null 契约。
                if (output.cbData == 0 || output.pbData == IntPtr.Zero)
                {
                    return null;
                }

                byte[] plaintext = new byte[output.cbData];
                Marshal.Copy(output.pbData, plaintext, 0, plaintext.Length);
                return plaintext;
            }
            finally
            {
                if (output.pbData != IntPtr.Zero)
                {
                    // 非托管缓冲区里是明文，释放前先清零，避免释放后仍残留在进程堆中。
                    if (output.cbData > 0)
                    {
                        CryptographicOperations.ZeroMemory(new Span<byte>((void*)output.pbData, (int)output.cbData));
                    }

                    CryptoInterop.LocalFree(output.pbData);
                }
            }
        }
    }
}
