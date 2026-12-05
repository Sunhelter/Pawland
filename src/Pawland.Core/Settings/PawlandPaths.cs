namespace Pawland.Core.Settings;

/// <summary>Pawland 在用户目录下的固定路径。仅在组合根使用，测试使用临时目录。</summary>
public static class PawlandPaths
{
    /// <summary><c>%APPDATA%</c> 下的应用目录名。</summary>
    public const string AppFolderName = "Pawland";

    /// <summary>配置文件名。</summary>
    public const string SettingsFileName = "settings.json";

    /// <summary>加密凭据的存放目录名。</summary>
    public const string CredentialsFolderName = "credentials";

    /// <summary>快照缓存的存放目录名。</summary>
    public const string CacheFolderName = "cache";

    /// <summary>运行日志的存放目录名。</summary>
    public const string LogsFolderName = "logs";

    /// <summary><c>%APPDATA%\Pawland</c>。</summary>
    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        AppFolderName);

    /// <summary><c>%APPDATA%\Pawland\settings.json</c>。</summary>
    public static string SettingsFile => Path.Combine(SettingsDirectory, SettingsFileName);

    /// <summary><c>%APPDATA%\Pawland\credentials</c>，存放 <see cref="Pawland.Core.Security.ISecretStore"/> 的密文（ADR-0007）。</summary>
    public static string CredentialsDirectory => Path.Combine(SettingsDirectory, CredentialsFolderName);

    /// <summary><c>%APPDATA%\Pawland\cache</c>，存放天气与模型用量快照的离线缓存（ADR-0007）。</summary>
    public static string CacheDirectory => Path.Combine(SettingsDirectory, CacheFolderName);

    /// <summary><c>%APPDATA%\Pawland\logs</c>，存放脱敏后的诊断日志，每天一个 <c>yyyyMMdd.log</c>。</summary>
    public static string LogsDirectory => Path.Combine(SettingsDirectory, LogsFolderName);
}
