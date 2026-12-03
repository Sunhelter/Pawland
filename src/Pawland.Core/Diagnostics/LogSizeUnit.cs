namespace Pawland.Core.Diagnostics;

/// <summary>日志目录容量上限的单位。换算固定按 <c>1024</c> 进制。</summary>
/// <remarks>枚举名即写入 <c>settings.json</c> 的字符串，改动名字会让旧配置读回默认值。</remarks>
public enum LogSizeUnit
{
    /// <summary>千字节（1024 字节）。</summary>
    KB = 0,

    /// <summary>兆字节（1024 KB）。</summary>
    MB = 1,

    /// <summary>吉字节（1024 MB）。</summary>
    GB = 2,
}
