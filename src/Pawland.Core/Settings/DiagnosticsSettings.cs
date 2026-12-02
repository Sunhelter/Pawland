using Pawland.Core.Diagnostics;

namespace Pawland.Core.Settings;

/// <summary>诊断日志的开关级别。</summary>
public sealed class DiagnosticsSettings
{
    /// <summary>最低记录级别；默认只记错误，排查问题时才放宽。</summary>
    public LogLevel MinimumLevel { get; set; } = LogLevel.Error;
}
