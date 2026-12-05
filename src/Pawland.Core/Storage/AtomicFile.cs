using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Pawland.Core.Storage;

/// <summary>
/// 本地文件的原子落盘工具：先写入独立临时文件并刷新至磁盘，再原子替换目标路径。
/// </summary>
/// <remarks>
/// <para>目标已存在时使用 <see cref="File.Replace(string, string, string?)"/> 保留原子性并同步写出备份；
/// 目标不存在时直接 <see cref="File.Move(string, string, bool)"/>。</para>
/// <para>通过前置存在性判断避免首次写入时依赖 <see cref="FileNotFoundException"/> 回退，
/// 防止调试器在启用首次异常中断时报错，并减少异常路径开销。</para>
/// </remarks>
internal static class AtomicFile
{
    private const string TempFileSuffix = ".tmp";

    /// <summary>将对象序列化为 JSON 并原子写入目标路径。</summary>
    /// <typeparam name="T">序列化数据类型。</typeparam>
    /// <param name="targetPath">目标文件路径。</param>
    /// <param name="value">要写入的对象实例。</param>
    /// <param name="typeInfo">源生成序列化元数据。</param>
    /// <param name="backupPath">替换时写出的备份路径；为 <see langword="null"/> 时不保留备份。</param>
    /// <exception cref="IOException">目录不可写或磁盘写入失败时抛出。</exception>
    /// <exception cref="UnauthorizedAccessException">目标路径无写入权限时抛出。</exception>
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

        // 临时文件名附加 GUID，避免多实例或并发写入互相覆盖。
        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + TempFileSuffix;
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, typeInfo);
                // 刷新至物理磁盘后再替换，避免断电留下空白文件。
                stream.Flush(flushToDisk: true);
            }

            Commit(tempPath, targetPath, backupPath);
        }
        finally
        {
            TryDelete(tempPath);
        }
    }

    /// <summary>将临时文件原子移动到目标路径。</summary>
    /// <param name="tempPath">已完成写入的临时文件。</param>
    /// <param name="targetPath">目标文件；不存在时直接落位。</param>
    /// <param name="backupPath">替换时写出的备份文件；为 <see langword="null"/> 时不保留备份。</param>
    /// <exception cref="IOException">磁盘错误或目标被占用时抛出，由调用方决定是否忽略。</exception>
    internal static void Commit(string tempPath, string targetPath, string? backupPath = null)
    {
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
            // 目标文件在检查与替换之间被其他实例删除时直接覆盖落位。
            File.Move(tempPath, targetPath, overwrite: true);
        }
    }

    /// <summary>清理临时文件，失败时静默忽略。</summary>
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
