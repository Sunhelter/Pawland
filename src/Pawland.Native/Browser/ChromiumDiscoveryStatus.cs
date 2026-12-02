namespace Pawland.Native.Browser;

/// <summary>
/// Chromium 远程调试端点的探测结果状态（ADR-0007）。界面据此区分「用户没开远程调试」
/// 与「文件存在但内容不对」，给出不同的操作指引。
/// </summary>
public enum ChromiumDiscoveryStatus
{
    /// <summary>已找到可用的调试端点。</summary>
    Found = 0,

    /// <summary>已检查的候选目录里都没有 <c>DevToolsActivePort</c>，通常是没开启远程调试。</summary>
    PortFileMissing = 1,

    /// <summary>找到了端口文件，但内容不符合标准两行格式或端口越界。</summary>
    InvalidPortFile = 2,

    /// <summary>自定义目录未填写、不存在，或其中没有端口文件。</summary>
    CustomDirectoryUnavailable = 3,

    /// <summary>端口文件存在，但被其他进程独占或权限不足，本次无法读取。</summary>
    PortFileUnreadable = 4,
}
