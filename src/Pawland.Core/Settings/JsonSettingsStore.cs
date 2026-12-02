using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Pawland.Core.Settings;

/// <summary>
/// 基于 <see cref="System.Text.Json"/> 的配置文件存储。写入采用「临时文件 + 原子替换」，
/// 读取失败时隔离损坏文件并回退到备份或默认值（ADR-0005）。
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    /// <summary>上一份可用配置的备份后缀，由 <see cref="File.Replace(string, string, string)"/> 原子生成。</summary>
    public const string BackupFileSuffix = ".bak";

    /// <summary>损坏文件被隔离时追加的后缀。</summary>
    public const string CorruptFileSuffix = ".corrupt";

    private const string TempFileSuffix = ".tmp";

    /// <summary>源生成的序列化入口，见 <see cref="SettingsJsonContext"/>。</summary>
    private static readonly JsonTypeInfo<PawlandSettings> SettingsTypeInfo = SettingsJsonContext.Default.PawlandSettings;

    private readonly Lock _gate = new();
    private readonly string _filePath;

    /// <param name="filePath">配置文件完整路径，目录由保存时自动创建。</param>
    public JsonSettingsStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    /// <inheritdoc />
    public string FilePath => _filePath;

    /// <summary>备份文件路径，即 <c>settings.json.bak</c>。</summary>
    public string BackupFilePath => _filePath + BackupFileSuffix;

    /// <summary>损坏文件隔离路径，即 <c>settings.json.corrupt</c>。</summary>
    public string CorruptFilePath => _filePath + CorruptFileSuffix;

    /// <inheritdoc />
    public PawlandSettings Load()
    {
        lock (_gate)
        {
            // 文件不存在属于首次启动的正常情况，直接用默认值，不去翻备份。
            if (!File.Exists(_filePath))
            {
                return PawlandSettings.CreateDefault();
            }

            ReadOutcome outcome = TryRead(_filePath, out PawlandSettings? settings);
            if (outcome == ReadOutcome.Loaded)
            {
                return settings!;
            }

            // 只有内容确实无法解析才隔离；文件被占用这类临时故障保持原样，下次启动再读。
            if (outcome == ReadOutcome.Corrupt)
            {
                QuarantineCorruptFile();
            }

            if (TryRead(BackupFilePath, out PawlandSettings? backup) != ReadOutcome.Loaded)
            {
                return PawlandSettings.CreateDefault();
            }

            // 主文件已被隔离时把备份回写成主文件，否则本次会话没触发保存的话，下次启动又会退回默认值。
            // 仅「损坏」才回写：只是被占用时主文件可能完好，不能拿备份覆盖它。
            if (outcome == ReadOutcome.Corrupt)
            {
                RestorePrimaryFromBackup();
            }

            return backup!;
        }
    }

    /// <inheritdoc />
    public void Save(PawlandSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_gate)
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // 临时文件名带 GUID：多实例或并发保存时互不覆盖。
            string tempPath = _filePath + "." + Guid.NewGuid().ToString("N") + TempFileSuffix;
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, settings, SettingsTypeInfo);
                    // 落盘后再替换，避免断电时留下只有文件名没有内容的配置。
                    stream.Flush(flushToDisk: true);
                }

                try
                {
                    // 目标存在时原子替换并顺手写出备份；目标不存在会抛 FileNotFoundException。
                    File.Replace(tempPath, _filePath, BackupFilePath, ignoreMetadataErrors: true);
                }
                catch (FileNotFoundException)
                {
                    // 首次写入，或目标被另一个实例抢先删掉：直接落位，overwrite 兜住后者。
                    File.Move(tempPath, _filePath, overwrite: true);
                }
            }
            finally
            {
                TryDelete(tempPath);
            }
        }
    }

    /// <summary>读取并解析一个配置文件，失败时区分「内容损坏」与「暂时读不到」两种情形。</summary>
    private static ReadOutcome TryRead(string path, out PawlandSettings? settings)
    {
        settings = null;

        try
        {
            if (!File.Exists(path))
            {
                return ReadOutcome.Missing;
            }

            // 允许删除共享：写入方用 File.Replace 换文件时读取不会互相阻塞。
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            PawlandSettings? parsed = JsonSerializer.Deserialize(stream, SettingsTypeInfo);
            if (parsed is null)
            {
                return ReadOutcome.Corrupt;
            }

            parsed.Normalize();
            settings = parsed;
            return ReadOutcome.Loaded;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            return ReadOutcome.Corrupt;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ReadOutcome.Unreadable;
        }
    }

    /// <summary>把解析失败的文件改名隔离，保留现场供排查；隔离不成功也不影响回退。</summary>
    private void QuarantineCorruptFile()
    {
        try
        {
            File.Move(_filePath, CorruptFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件被其他进程占用时无法隔离，保持原样即可，下次启动会再试。
        }
    }

    /// <summary>用备份内容补回主文件，让恢复结果活到下次启动；失败只影响这次回写，不影响本次读取。</summary>
    private void RestorePrimaryFromBackup()
    {
        try
        {
            File.Copy(BackupFilePath, _filePath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 隔离失败（主文件仍在）或目录不可写时跳过，本次已经拿到备份内容。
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
            // 临时文件残留不影响正确性，留给系统清理。
        }
    }

    /// <summary>单个文件的一次读取结果。</summary>
    private enum ReadOutcome
    {
        /// <summary>文件不存在。</summary>
        Missing,

        /// <summary>文件存在但暂时读不到（被占用、权限不足等），不代表内容损坏。</summary>
        Unreadable,

        /// <summary>文件内容无法解析为配置。</summary>
        Corrupt,

        /// <summary>读取成功。</summary>
        Loaded,
    }
}
