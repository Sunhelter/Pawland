using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Pawland.Core.Storage;

namespace Pawland.Core.Capsules;

/// <summary>
/// 通用原子 JSON 缓存（ADR-0007）。采用与 <see cref="Settings.JsonSettingsStore"/> 相同的
/// 「临时文件 + 原子替换」机制，供天气与模型用量快照复用。
/// </summary>
/// <typeparam name="T">缓存内容类型，必须为引用类型，以便用 <see langword="null"/> 表示无可用缓存。</typeparam>
/// <remarks>
/// <para>读取不抛出异常：文件缺失、内容损坏或被独占占用均返回 <see langword="null"/>，
/// 内容损坏时同时将原文件重命名隔离为 <c>.corrupt</c> 以便排查。</para>
/// <para>写入可能抛出 <see cref="IOException"/> 等磁盘异常，由调用方决定是否降级；
/// 缓存仅用于加速与离线回退，写入失败不应中断主流程。</para>
/// </remarks>
public sealed class JsonFileCache<T>
    where T : class
{
    /// <summary>损坏文件被隔离时追加的后缀。</summary>
    public const string CorruptFileSuffix = ".corrupt";

    private readonly Lock _gate = new();
    private readonly string _filePath;
    private readonly JsonTypeInfo<T> _typeInfo;

    /// <summary>构造 JSON 文件缓存。</summary>
    /// <param name="filePath">缓存文件的完整路径，目录在写入时自动创建。</param>
    /// <param name="typeInfo">源生成序列化元数据，例如 <c>CapsulesJsonContext.Default.WeatherSnapshot</c>。</param>
    public JsonFileCache(string filePath, JsonTypeInfo<T> typeInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(typeInfo);

        _filePath = filePath;
        _typeInfo = typeInfo;
    }

    /// <summary>缓存文件完整路径。</summary>
    public string FilePath => _filePath;

    /// <summary>损坏文件隔离后的路径。</summary>
    public string CorruptFilePath => _filePath + CorruptFileSuffix;

    /// <summary>从磁盘读取缓存内容。</summary>
    /// <returns>缓存内容；文件缺失、内容损坏或暂时无法读取时返回 <see langword="null"/>。</returns>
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
                // 允许删除共享，避免写入方替换文件时互相阻塞。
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
                // 内容损坏时隔离原文件后按无缓存处理。
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 文件被占用或权限不足时暂不隔离，保持原文件。
                return null;
            }

            Quarantine();
            return null;
        }
    }

    /// <summary>写入缓存，先写临时文件再原子替换目标文件。</summary>
    /// <param name="value">要写入的缓存对象。</param>
    /// <exception cref="IOException">目录不可写或磁盘写入出错时抛出，由调用方决定是否降级。</exception>
    /// <exception cref="UnauthorizedAccessException">目标目录无写入权限时抛出。</exception>
    public void Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_gate)
        {
            AtomicFile.WriteJson(_filePath, value, _typeInfo);
        }
    }

    /// <summary>删除缓存文件。</summary>
    /// <returns>成功删除文件时为 <see langword="true"/>；文件不存在或删除失败时为 <see langword="false"/>。</returns>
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

    /// <summary>将解析失败的文件改名隔离以便排查；隔离失败时不影响返回值。</summary>
    private void Quarantine()
    {
        try
        {
            File.Move(_filePath, CorruptFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件被其他进程占用时保持原样。
        }
    }
}
