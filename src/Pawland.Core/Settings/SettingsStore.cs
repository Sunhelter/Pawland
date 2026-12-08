using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Pawland.Core.Storage;

namespace Pawland.Core.Settings;

/// <summary>配置存储契约：读取失败回退默认值，写入具备原子性（ADR-0005）。</summary>
public interface ISettingsStore
{
    string FilePath { get; }
    PawlandSettings Load();
    void Save(PawlandSettings settings);
}

/// <summary>
/// 基于 <see cref="System.Text.Json"/> 的配置文件存储：写入采用「临时文件 + 原子替换」，
/// 读取损坏时隔离主文件并回退到备份或默认值（ADR-0005）。
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    public const string BackupFileSuffix = ".bak";
    public const string CorruptFileSuffix = ".corrupt";

    private static readonly JsonTypeInfo<PawlandSettings> SettingsTypeInfo = SettingsJsonContext.Default.PawlandSettings;

    private readonly Lock _gate = new();
    private readonly string _filePath;

    public JsonSettingsStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public string FilePath => _filePath;
    public string BackupFilePath => _filePath + BackupFileSuffix;
    public string CorruptFilePath => _filePath + CorruptFileSuffix;

    public PawlandSettings Load()
    {
        lock (_gate)
        {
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

            // 主文件已隔离时补回备份，避免占用态下误覆盖完好主文件。
            if (outcome == ReadOutcome.Corrupt)
            {
                RestorePrimaryFromBackup();
            }

            return backup!;
        }
    }

    public void Save(PawlandSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        lock (_gate)
        {
            AtomicFile.WriteJson(_filePath, settings, SettingsTypeInfo, BackupFilePath);
        }
    }

    private static ReadOutcome TryRead(string path, out PawlandSettings? settings)
    {
        settings = null;

        try
        {
            if (!File.Exists(path))
            {
                return ReadOutcome.Missing;
            }

            // 允许删除共享，避免并发写入方通过 File.Replace 替换文件时相互阻塞。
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

    private void QuarantineCorruptFile()
    {
        try
        {
            File.Move(_filePath, CorruptFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 文件被占用时无法隔离，保持原样并继续回退。
        }
    }

    private void RestorePrimaryFromBackup()
    {
        try
        {
            File.Copy(BackupFilePath, _filePath, overwrite: false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 回写失败时仍持有内存中的备份副本，不影响本次读取。
        }
    }

    private enum ReadOutcome
    {
        Missing,
        Unreadable,
        Corrupt,
        Loaded,
    }
}

/// <summary>配置序列化的源生成上下文（ADR-0005），兼顾启动开销与裁剪/AOT 兼容性。</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true,
    UseStringEnumConverter = true,
    WriteIndented = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(PawlandSettings))]
[JsonSerializable(typeof(WeatherSettings))]
[JsonSerializable(typeof(AiQuotaSettings))]
[JsonSerializable(typeof(DiagnosticsSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext
{
}

/// <summary>Pawland 在用户目录下的固定路径约定。</summary>
public static class PawlandPaths
{
    public const string AppFolderName = "Pawland";
    public const string SettingsFileName = "settings.json";
    public const string CredentialsFolderName = "credentials";
    public const string CacheFolderName = "cache";
    public const string LogsFolderName = "logs";

    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        AppFolderName);

    public static string SettingsFile => Path.Combine(SettingsDirectory, SettingsFileName);
    public static string CredentialsDirectory => Path.Combine(SettingsDirectory, CredentialsFolderName);
    public static string CacheDirectory => Path.Combine(SettingsDirectory, CacheFolderName);
    public static string LogsDirectory => Path.Combine(SettingsDirectory, LogsFolderName);
}
