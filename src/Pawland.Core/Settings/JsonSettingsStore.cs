using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Pawland.Core.Storage;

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

    /// <summary>源生成的序列化入口，见 <see cref="SettingsJsonContext"/>。</summary>
    private static readonly JsonTypeInfo<PawlandSettings> SettingsTypeInfo = SettingsJsonContext.Default.PawlandSettings;

    private readonly Lock _gate = new();
    private readonly string _filePath;

    /// <summary>构造 JSON 配置文件存储实例。</summary>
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
            // 文件不存在属于首次启动的正常情况，直接返回默认值，不读取备份。
            if (!File.Exists(_filePath))
            {
                return PawlandSettings.CreateDefault();
            }

            ReadOutcome outcome = TryRead(_filePath, out PawlandSettings? settings);
            if (outcome == ReadOutcome.Loaded)
            {
                return settings!;
            }

            // 仅在内容无法解析时隔离；文件被占用等临时故障保持原样。
            if (outcome == ReadOutcome.Corrupt)
            {
                QuarantineCorruptFile();
            }

            if (TryRead(BackupFilePath, out PawlandSettings? backup) != ReadOutcome.Loaded)
            {
                return PawlandSettings.CreateDefault();
            }

            // 主文件已被隔离时将备份回写为主文件，确保恢复结果在下次启动时依然有效；
            // 仅「损坏」时回写，避免占用态下覆盖可能完好的主文件。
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
            AtomicFile.WriteJson(_filePath, settings, SettingsTypeInfo, BackupFilePath);
        }
    }

    /// <summary>读取并解析配置文件，失败时区分「内容损坏」与「暂时无法读取」两种情形。</summary>
    private static ReadOutcome TryRead(string path, out PawlandSettings? settings)
    {
        settings = null;

        try
        {
            if (!File.Exists(path))
            {
                return ReadOutcome.Missing;
            }

            // 允许删除共享，避免写入方通过 File.Replace 替换文件时相互阻塞。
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

    /// <summary>将解析失败的文件改名隔离以便排查；隔离失败不影响回退。</summary>
    private void QuarantineCorruptFile()
    {
        try
        {
            File.Move(_filePath, CorruptFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件被其他进程占用时无法隔离，保持原样。
        }
    }

    /// <summary>从备份补回主文件以确保恢复结果持久化；失败仅影响本次回写，不影响本次读取。</summary>
    private void RestorePrimaryFromBackup()
    {
        try
        {
            File.Copy(BackupFilePath, _filePath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 隔离失败（主文件仍在）或目录不可写时跳过，已持有内存备份副本。
        }
    }

    /// <summary>单个文件的一次读取结果。</summary>
    private enum ReadOutcome
    {
        /// <summary>文件不存在。</summary>
        Missing,

        /// <summary>文件存在但暂时无法读取（被占用、权限不足等），不代表内容损坏。</summary>
        Unreadable,

        /// <summary>文件内容无法解析为配置。</summary>
        Corrupt,

        /// <summary>读取成功。</summary>
        Loaded,
    }
}
