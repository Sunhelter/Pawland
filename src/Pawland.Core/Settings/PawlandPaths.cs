namespace Pawland.Core.Settings;

/// <summary>Pawland 在用户目录下的固定路径。只在组合根使用，测试走任意临时路径。</summary>
public static class PawlandPaths
{
    /// <summary>`%APPDATA%` 下的应用目录名。</summary>
    public const string AppFolderName = "Pawland";

    /// <summary>配置文件名。</summary>
    public const string SettingsFileName = "settings.json";

    /// <summary>`%APPDATA%\Pawland`。</summary>
    public static string SettingsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        AppFolderName);

    /// <summary>`%APPDATA%\Pawland\settings.json`。</summary>
    public static string SettingsFile => Path.Combine(SettingsDirectory, SettingsFileName);
}
