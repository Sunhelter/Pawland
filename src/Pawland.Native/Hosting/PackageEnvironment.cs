using Pawland.Native.Interop;
using Windows.Storage;

namespace Pawland.Native.Hosting;

/// <summary>
/// MSIX 打包运行环境探测与路径解析
/// </summary>
public static class PackageEnvironment
{
    /// <summary>
    /// 检测当前进程是否运行于 MSIX 打包环境
    /// </summary>
    public static bool IsPackaged()
    {
        uint length = 0;
        int result = HostingInterop.GetCurrentPackageFullName(ref length, IntPtr.Zero);
        return result != HostingInterop.APPMODEL_ERROR_NO_PACKAGE
            && (result == HostingInterop.ERROR_SUCCESS || result == HostingInterop.ERROR_INSUFFICIENT_BUFFER);
    }

    /// <summary>
    /// 解析打包环境下的物理默认配置目录
    /// </summary>
    public static string? TryGetPackagedRoamingDirectory(string appFolderName)
        => ResolvePackagedRoamingDirectory(appFolderName, IsPackaged(), TryReadLocalCacheFolderPath);

    internal static string? ResolvePackagedRoamingDirectory(
        string appFolderName,
        bool isPackaged,
        Func<string?> localCacheFolderProvider)
    {
        ArgumentNullException.ThrowIfNull(localCacheFolderProvider);

        if (!isPackaged || string.IsNullOrWhiteSpace(appFolderName))
        {
            return null;
        }

        string trimmedFolderName = appFolderName.Trim();
        if (trimmedFolderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return null;
        }

        string? localCachePath;
        try
        {
            localCachePath = localCacheFolderProvider();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(localCachePath))
        {
            return null;
        }

        return Path.Combine(localCachePath.Trim(), "Roaming", trimmedFolderName);
    }

    private static string? TryReadLocalCacheFolderPath() => ApplicationData.Current.LocalCacheFolder.Path;
}
