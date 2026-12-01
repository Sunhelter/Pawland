namespace Pawland.Core.Settings;

/// <summary>启动与托盘行为。</summary>
public sealed class StartupSettings
{
    /// <summary>随 Windows 登录自动启动。Phase 0 只持久化，注册表写入随装机体验一起做。</summary>
    public bool RunAtStartup { get; set; }

    /// <summary>关闭主窗口时隐藏到托盘（<c>false</c> 表示直接退出）。</summary>
    public bool CloseToTray { get; set; } = true;
}
