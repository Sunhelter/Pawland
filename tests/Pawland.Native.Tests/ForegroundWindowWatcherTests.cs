using Pawland.Native.Windowing;

namespace Pawland.Native.Tests;

/// <summary>
/// 切窗监听的生命周期。测试进程没有消息泵，因此只验证钩子注册与释放，
/// 不期望收到事件；前台切换的真实行为由运行期人工验证。
/// </summary>
public sealed class ForegroundWindowWatcherTests
{
    [Fact]
    public void Start_RegistersHook()
    {
        using var watcher = new ForegroundWindowWatcher();

        Assert.True(watcher.Start());
        Assert.True(watcher.IsActive);
    }

    [Fact]
    public void Start_IsIdempotent()
    {
        using var watcher = new ForegroundWindowWatcher();

        Assert.True(watcher.Start());
        Assert.True(watcher.Start());
        Assert.True(watcher.IsActive);
    }

    [Fact]
    public void Dispose_UnhooksAndIsIdempotent()
    {
        var watcher = new ForegroundWindowWatcher();
        Assert.True(watcher.Start());

        watcher.Dispose();

        Assert.False(watcher.IsActive);
        watcher.Dispose();
    }

    [Fact]
    public void Start_AfterDispose_Throws()
    {
        var watcher = new ForegroundWindowWatcher();
        watcher.Dispose();

        Assert.Throws<ObjectDisposedException>(() => watcher.Start());
    }
}
