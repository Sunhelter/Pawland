using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Pawland.Core.Forms;
using Pawland.Core.Storage;

namespace Pawland.Core.Settings;

/// <summary>
/// 配置存储契约
/// </summary>
public interface ISettingsStore
{
    string FilePath { get; }
    PawlandSettings Load();
    void Save(PawlandSettings settings);
}

/// <summary>
/// JSON 配置文件存储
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

internal sealed class IslandAppearanceJsonConverter : JsonConverter<IslandAppearance>
{
    public override IslandAppearance Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string? text = reader.GetString();
            if (string.Equals(text, "FloatingCapsule", StringComparison.OrdinalIgnoreCase))
            {
                return IslandAppearance.FloatingIsland;
            }

            return Enum.TryParse<IslandAppearance>(text, ignoreCase: true, out IslandAppearance parsed) &&
                   Enum.IsDefined(parsed)
                ? parsed
                : IslandAppearance.NotchAttached;
        }

        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int numeric))
        {
            return (IslandAppearance)numeric;
        }

        throw new JsonException("无法解析灵动岛外观枚举值。");
    }

    public override void Write(Utf8JsonWriter writer, IslandAppearance value, JsonSerializerOptions options)
        => writer.WriteStringValue(Enum.IsDefined(value) ? value.ToString() : IslandAppearance.NotchAttached.ToString());
}

/// <summary>
/// 配置序列化上下文
/// </summary>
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
[JsonSerializable(typeof(QuotaAccountConfig))]
[JsonSerializable(typeof(QuotaProviderBinding))]
[JsonSerializable(typeof(DiagnosticsSettings))]
[JsonSerializable(typeof(StoragePointerConfig))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext
{
}

/// <summary>
/// 用户目录路径约定
/// </summary>
public static class PawlandPaths
{
    private static readonly Lock DirectoryGate = new();
    private static string? _configuredDefaultSettingsDirectory;
    private static string? _configuredSettingsDirectory;

    public static string AppFolderName => AppBuildProfile.Current.AppFolderName;
    public const string SettingsFileName = "settings.json";
    public const string CredentialsFolderName = "credentials";
    public const string CacheFolderName = "cache";
    public const string LogsFolderName = "logs";

    public static string DefaultSettingsDirectory
    {
        get
        {
            lock (DirectoryGate)
            {
                return _configuredDefaultSettingsDirectory ?? GetStandardDefaultSettingsDirectory();
            }
        }
    }

    public static string SettingsDirectory
    {
        get
        {
            lock (DirectoryGate)
            {
                return _configuredSettingsDirectory
                    ?? _configuredDefaultSettingsDirectory
                    ?? GetStandardDefaultSettingsDirectory();
            }
        }
    }

    public static bool IsCustomSettingsDirectory
        => !StoragePathRules.AreSameDirectory(SettingsDirectory, DefaultSettingsDirectory);

    public static string SettingsFile => Path.Combine(SettingsDirectory, SettingsFileName);
    public static string CredentialsDirectory => Path.Combine(SettingsDirectory, CredentialsFolderName);
    public static string CacheDirectory => Path.Combine(SettingsDirectory, CacheFolderName);
    public static string LogsDirectory => Path.Combine(SettingsDirectory, LogsFolderName);

    /// <summary>
    /// 设置当前进程使用的默认数据根目录
    /// </summary>
    public static void ConfigureDefaultSettingsDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        string normalized = StoragePathRules.NormalizeDirectoryPath(directory);
        lock (DirectoryGate)
        {
            _configuredDefaultSettingsDirectory = normalized;
        }
    }

    /// <summary>
    /// 恢复系统标准的默认数据根目录
    /// </summary>
    public static void ResetDefaultSettingsDirectory()
    {
        lock (DirectoryGate)
        {
            _configuredDefaultSettingsDirectory = null;
        }
    }

    /// <summary>
    /// 设置当前进程生效的数据根目录
    /// </summary>
    public static void ConfigureSettingsDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);

        string normalized = StoragePathRules.NormalizeDirectoryPath(directory);
        lock (DirectoryGate)
        {
            _configuredSettingsDirectory = normalized;
        }
    }

    /// <summary>
    /// 恢复使用默认数据根目录
    /// </summary>
    public static void ResetSettingsDirectory()
    {
        lock (DirectoryGate)
        {
            _configuredSettingsDirectory = null;
        }
    }

    private static string GetStandardDefaultSettingsDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        AppFolderName);
}
