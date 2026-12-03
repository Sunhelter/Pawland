namespace Pawland.Core.Storage;

/// <summary>
/// JSON 落盘的最后一步：把已经写好的临时文件原子地放到目标路径。
/// </summary>
/// <remarks>
/// <para>目标已存在时用 <see cref="File.Replace(string, string, string?)"/> 保留原子性并顺手写出备份；
/// 目标不存在（首次写入、或用户清空过数据目录）时直接 <see cref="File.Move(string, string, bool)"/>。</para>
/// <para>不能反过来「先 Replace、靠它抛 <see cref="FileNotFoundException"/> 再回退」：异常虽是预期分支，
/// 但调试器会把它当启动期错误报出来，也让首次写入这条正常路径多一次异常开销。</para>
/// </remarks>
internal static class AtomicFile
{
    /// <summary>把临时文件落到目标路径。</summary>
    /// <param name="tempPath">已经写好的临时文件。</param>
    /// <param name="targetPath">目标文件；不存在时直接落位。</param>
    /// <param name="backupPath">替换时写出的备份文件；为 <see langword="null"/> 时不保留备份。</param>
    /// <exception cref="IOException">磁盘错误或目标被占用时抛出，由调用方决定是否忽略。</exception>
    internal static void Commit(string tempPath, string targetPath, string? backupPath = null)
    {
        if (!File.Exists(targetPath))
        {
            File.Move(tempPath, targetPath, overwrite: true);
            return;
        }

        try
        {
            File.Replace(tempPath, targetPath, backupPath, ignoreMetadataErrors: true);
        }
        catch (FileNotFoundException)
        {
            // 目标在这两步之间被另一个实例删掉：直接落位，overwrite 覆盖这一竞争。
            File.Move(tempPath, targetPath, overwrite: true);
        }
    }
}
