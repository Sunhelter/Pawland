using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Pawland.Core.Storage;

/// <summary>本地文件的原子落盘工具：先写入临时文件并刷新至磁盘，再原子替换目标路径。</summary>
internal static class AtomicFile
{
    private const string TempFileSuffix = ".tmp";

    internal static void WriteJson<T>(
        string targetPath,
        T value,
        JsonTypeInfo<T> typeInfo,
        string? backupPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(typeInfo);

        string? directory = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        // 临时文件名附加 GUID，避免并发写入互相覆盖。
        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + TempFileSuffix;
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, typeInfo);
                // 刷新至物理磁盘后再替换，避免异常断电留下空文件。
                stream.Flush(flushToDisk: true);
            }

            Commit(tempPath, targetPath, backupPath);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    internal static void Commit(string tempPath, string targetPath, string? backupPath = null)
    {
        // 前置存在性检查可避免首次落盘触发 FileNotFoundException 异常路径。
        if (!File.Exists(targetPath))
        {
            File.Move(tempPath, targetPath, overwrite: true);
            return;
        }

        try
        {
            File.Replace(tempPath, targetPath, backupPath, ignoreMetadataErrors: true);
        }
        catch (FileNotFoundException)
        {
            File.Move(tempPath, targetPath, overwrite: true);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时文件残留不影响已提交结果。
        }
    }
}
