namespace Pawland.Core.Diagnostics;

/// <summary>日志级别，数值越大越严重；低于当前最低级别的记录不落盘。</summary>
public enum LogLevel
{
    /// <summary>排查用的过程信息。</summary>
    Debug = 0,

    /// <summary>关键状态变化（启动、刷新完成、设置保存）。</summary>
    Information = 1,

    /// <summary>可恢复的失败（单源采集失败、缓存过期）。</summary>
    Warning = 2,

    /// <summary>被捕获后不再上抛的异常。</summary>
    Error = 3,
}
