using System.Runtime.InteropServices;

namespace Pawland.Native.Interop;

/// <summary>
/// DPAPI 数据保护（<c>crypt32.dll</c>）与本地内存释放（<c>kernel32.dll</c>）的 P/Invoke 声明（ADR-0007）。
/// 只用于当前用户作用域下的凭据加解密，不涉及证书、密钥容器等其他 crypt32 能力。
/// </summary>
internal static partial class CryptoInterop
{
    /// <summary>
    /// <c>CRYPTPROTECT_UI_FORBIDDEN</c>：禁止 DPAPI 弹出任何界面。
    /// 后台线程没有消息循环，一旦触发提示框就会永久阻塞，因此所有调用都必须带上该标志。
    /// </summary>
    internal const uint CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    /// <summary>
    /// 使用当前用户密钥加密数据。<paramref name="pOptionalEntropy"/> 指向额外的熵 <see cref="DATA_BLOB"/>，
    /// 传入 <see cref="IntPtr.Zero"/> 表示不使用；<paramref name="pvReserved"/> 与 <paramref name="pPromptStruct"/> 必须为空。
    /// </summary>
    /// <param name="pDataIn">待加密的明文块。</param>
    /// <param name="szDataDescr">可选的描述文本，仅用于调试，不参与加密。</param>
    /// <param name="pOptionalEntropy">指向熵 <see cref="DATA_BLOB"/> 的指针，可为 <see cref="IntPtr.Zero"/>。</param>
    /// <param name="pvReserved">保留参数，必须为 <see cref="IntPtr.Zero"/>。</param>
    /// <param name="pPromptStruct">保留参数，必须为 <see cref="IntPtr.Zero"/>（禁止 UI）。</param>
    /// <param name="dwFlags">加密选项，使用 <see cref="CRYPTPROTECT_UI_FORBIDDEN"/>。</param>
    /// <param name="pDataOut">输出密文块，调用方负责用 <see cref="LocalFree"/> 释放其 <c>pbData</c>。</param>
    /// <returns>成功返回 <see langword="true"/>。</returns>
    [LibraryImport("crypt32.dll", EntryPoint = "CryptProtectData", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CryptProtectData(
        ref DATA_BLOB pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    /// <summary>
    /// 使用当前用户密钥解密数据。解密失败（跨用户、跨熵或密文被篡改）时返回 <see langword="false"/>，
    /// 错误码由 <see cref="Marshal.GetLastPInvokeError"/> 提供。
    /// </summary>
    /// <param name="pDataIn">待解密的密文块。</param>
    /// <param name="ppszDataDescr">可选的描述输出指针，传 <see cref="IntPtr.Zero"/> 表示不需要。</param>
    /// <param name="pOptionalEntropy">指向熵 <see cref="DATA_BLOB"/> 的指针，可为 <see cref="IntPtr.Zero"/>。</param>
    /// <param name="pvReserved">保留参数，必须为 <see cref="IntPtr.Zero"/>。</param>
    /// <param name="pPromptStruct">保留参数，必须为 <see cref="IntPtr.Zero"/>（禁止 UI）。</param>
    /// <param name="dwFlags">解密选项，使用 <see cref="CRYPTPROTECT_UI_FORBIDDEN"/>。</param>
    /// <param name="pDataOut">输出明文块，调用方负责用 <see cref="LocalFree"/> 释放其 <c>pbData</c>。</param>
    /// <returns>成功返回 <see langword="true"/>。</returns>
    [LibraryImport("crypt32.dll", EntryPoint = "CryptUnprotectData", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool CryptUnprotectData(
        ref DATA_BLOB pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        uint dwFlags,
        out DATA_BLOB pDataOut);

    /// <summary>
    /// 释放 <c>LocalAlloc</c> 系列（含 crypt32 输出缓冲区）分配的内存。
    /// 传入非 <c>LocalAlloc</c> 指针属于未定义行为，因此只用于 <see cref="DATA_BLOB.pbData"/>。
    /// </summary>
    /// <param name="hMem">待释放的内存指针。</param>
    /// <returns>成功时为 <see cref="IntPtr.Zero"/>。</returns>
    [LibraryImport("kernel32.dll", EntryPoint = "LocalFree")]
    internal static partial IntPtr LocalFree(IntPtr hMem);
}

/// <summary>
/// <c>DATA_BLOB</c>：Windows 通用二进制缓冲区描述（<c>wincrypt.h</c>）。
/// <c>cbData</c> 为字节数，<c>pbData</c> 指向非托管内存或已固定（pinned）的托管内存。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct DATA_BLOB
{
    /// <summary>缓冲区字节数。</summary>
    internal uint cbData;

    /// <summary>缓冲区首地址。</summary>
    internal IntPtr pbData;
}
