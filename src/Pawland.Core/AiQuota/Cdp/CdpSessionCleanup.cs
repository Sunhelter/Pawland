namespace Pawland.Core.AiQuota.Cdp;

/// <summary>会话收尾工具：断开连接失败不应影响本次采集结果。</summary>
internal static class CdpSessionCleanup
{
    /// <summary>尽力断开一个会话，吞掉所有非致命异常。</summary>
    /// <param name="client">CDP 客户端。</param>
    /// <param name="session">待断开的会话。</param>
    /// <returns>断开完成的任务。</returns>
    /// <remarks>
    /// 这里故意不使用调用方的取消令牌：调用方已取消时仍然要把会话摘掉，
    /// 否则浏览器的调试会话会一直挂在标签页上。
    /// </remarks>
    internal static async Task DetachQuietlyAsync(IChromiumCdpClient client, IChromiumCdpSession session)
    {
        try
        {
            await client.DetachFromTargetAsync(session, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 连接已断开或浏览器已退出时断开指令必然失败，忽略即可。
        }
    }
}
