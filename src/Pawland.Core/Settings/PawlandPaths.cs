namespace Pawland.Core.Settings;

/// <summary>Pawland 在用户目录下的固定路径。只在组合根使用，测试走任意临时路径。</summary>
public static class PawlandPaths
{
    /// <summary>`%APPDATA%` 下的应用目录名。</summary>
    public const string AppFolderName = "Pawland";

    /// <summary>配置文件名。</summary>
    public const string SettingsFileName = "settings.json";

    /// <summary>DPAPI 加密凭据的存放目录名。</summary>
    public const string CredentialsFolderName = "credentials";

    /// <summary>快照缓存的存放目录名。</summary>
    public const string CacheFolderName = "cache";

    /// <summary>运行错误日志的存放目录名。</summary>
    public const string LogsFolderName = "logs";

    /// <summary>AI 额度采集错误日志文件名（仅记录脱敏原因与会话存活时长，不记录凭据）。</summary>
    public const string QuotaErrorLogFileName = "quota-errors.log";

    /// <summary>`%APPDATA%\Pawland`。</summary>
    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        AppFolderName);

    /// <summary>`%APPDATA%\Pawland\settings.json`。</summary>
    public static string SettingsFile => Path.Combine(SettingsDirectory, SettingsFileName);

    /// <summary>`%APPDATA%\Pawland\credentials`，存放 <see cref="Pawland.Core.Security.ISecretStore"/> 的密文（ADR-0007）。</summary>
    public static string CredentialsDirectory => Path.Combine(SettingsDirectory, CredentialsFolderName);

    /// <summary>`%APPDATA%\Pawland\cache`，存放天气与 AI 额度快照的离线缓存（ADR-0007）。</summary>
    public static string CacheDirectory => Path.Combine(SettingsDirectory, CacheFolderName);

    /// <summary>`%APPDATA%\Pawland\logs`，存放脱敏后的诊断错误日志。</summary>
    public static string LogsDirectory => Path.Combine(SettingsDirectory, LogsFolderName);

    /// <summary>`%APPDATA%\Pawland\logs\quota-errors.log`，记录 AI 额度采集失败与会话过期时长，便于观察有效期。</summary>
    public static string QuotaErrorLogFile => Path.Combine(LogsDirectory, QuotaErrorLogFileName);
}
