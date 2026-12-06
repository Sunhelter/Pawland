namespace Pawland.Core.Diagnostics;

/// <summary>一次日志清理的结果：已删除的按天日志文件数与释放的字节数。</summary>
/// <param name="DeletedFiles">成功删除的文件数；被占用或权限不足的文件不计入。</param>
/// <param name="FreedBytes">这些文件清理前的大小总和。</param>
public readonly record struct LogCleanupResult(int DeletedFiles, long FreedBytes)
{
    /// <summary>未删除任何文件。</summary>
    public static LogCleanupResult Empty => default;

    /// <summary>是否确实删除了文件。</summary>
    public bool HasDeletedFiles => DeletedFiles > 0;
}
