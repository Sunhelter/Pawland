using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Pawland.Core.Capsules;

/// <summary>
/// 通用原子 JSON 缓存（ADR-0007）。沿用 <see cref="Settings.JsonSettingsStore"/> 的
/// 「临时文件 + 原子替换」写法，供天气与 AI 额度快照复用。
/// </summary>
/// <typeparam name="T">缓存内容类型，必须是引用类型，以便用 <see langword="null"/> 表示「没有可用缓存」。</typeparam>
/// <remarks>
/// <para>读取永不抛异常：文件缺失、内容损坏、被独占占用都返回 <see langword="null"/>，
/// 内容损坏时还会把原文件改名隔离为 <c>.corrupt</c> 供排查。</para>
/// <para>写入会抛 <see cref="IOException"/> 之类的磁盘错误，由调用方决定是否降级；
/// 缓存只是加速与离线兜底，写失败不该中断主流程。</para>
/// </remarks>
public sealed class JsonFileCache<T>
    where T : class
{
    /// <summary>损坏文件被隔离时追加的后缀。</summary>
    public const string CorruptFileSuffix = ".corrupt";

    private const string TempFileSuffix = ".tmp";

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly JsonTypeInfo<T> _typeInfo;

    /// <param name="filePath">缓存文件的完整路径，目录在写入时自动创建。</param>
    /// <param name="typeInfo">该类型的源生成序列化元数据，例如 <c>CapsulesJsonContext.Default.WeatherSnapshot</c>。</param>
    public JsonFileCache(string filePath, JsonTypeInfo<T> typeInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(typeInfo);

        _filePath = filePath;
        _typeInfo = typeInfo;
    }

    /// <summary>缓存文件的完整路径。</summary>
    public string FilePath => _filePath;

    /// <summary>损坏文件隔离后的路径。</summary>
    public string CorruptFilePath => _filePath + CorruptFileSuffix;

    /// <summary>读取缓存内容。</summary>
    /// <returns>缓存内容；文件缺失、内容损坏或暂时读不到时返回 <see langword="null"/>。</returns>
    public T? Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_filePath))
            {
                return null;
            }

            try
            {
                // 允许删除共享：写入方替换文件时读取不会互相阻塞。
                using var stream = new FileStream(
                    _filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read | FileShare.Delete);

                T? value = JsonSerializer.Deserialize(stream, _typeInfo);
                if (value is not null)
                {
                    return value;
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // 内容损坏：隔离现场后按「没有缓存」处理。
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 被占用或权限不足属于暂时读不到，保持原文件不动。
                return null;
            }

            Quarantine();
            return null;
        }
    }

    /// <summary>写入缓存，先写临时文件再原子替换目标文件。</summary>
    /// <param name="value">要写入的内容。</param>
    /// <exception cref="IOException">目录不可写或磁盘出错时抛出，由调用方决定是否忽略。</exception>
    /// <exception cref="UnauthorizedAccessException">目标目录没有写入权限时抛出。</exception>
    public void Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_gate)
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 临时文件名带 GUID：多实例或并发写入时互不覆盖。
            string tempPath = _filePath + "." + Guid.NewGuid().ToString("N") + TempFileSuffix;
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, value, _typeInfo);
                    stream.Flush(flushToDisk: true);
                }

                try
                {
                    // 目标存在时原子替换；目标不存在会抛 FileNotFoundException。
                    File.Replace(tempPath, _filePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                }
                catch (FileNotFoundException)
                {
                    // 首次写入，或目标被另一个实例抢先删掉：直接落位。
                    File.Move(tempPath, _filePath, overwrite: true);
                }
            }
            finally
            {
                TryDelete(tempPath);
            }
        }
    }

    /// <summary>删除缓存文件。</summary>
    /// <returns>确实删除了文件时为 <see langword="true"/>；文件不存在或删除失败时为 <see langword="false"/>。</returns>
    public bool Delete()
    {
        lock (_gate)
        {
            try
            {
                if (!File.Exists(_filePath))
                {
                    return false;
                }

                File.Delete(_filePath);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>把解析失败的文件改名隔离，保留现场供排查；隔离不成功也不影响返回值。</summary>
    private void Quarantine()
    {
        try
        {
            File.Move(_filePath, CorruptFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件被其他进程占用时无法隔离，保持原样即可。
        }
    }

    /// <summary>删除临时文件，失败时留给系统清理。</summary>
    /// <param name="path">临时文件路径。</param>
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 临时文件残留不影响正确性。
        }
    }
}
