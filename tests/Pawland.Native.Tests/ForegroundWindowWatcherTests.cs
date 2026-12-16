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

    [Fact]
    public void OnWinEvent_ForwardsForegroundHandle()
    {
        using var watcher = new ForegroundWindowWatcher();
        IntPtr? received = null;
        watcher.ForegroundWindowChanged += (_, e) => received = e.Handle;

        watcher.OnWinEvent(IntPtr.Zero, 0x0003, new IntPtr(0x1234), 0, 0, 0, 0);

        Assert.Equal(new IntPtr(0x1234), received);
    }

    [Fact]
    public void OnWinEvent_IgnoresNullWindow()
    {
        using var watcher = new ForegroundWindowWatcher();
        bool raised = false;
        watcher.ForegroundWindowChanged += (_, _) => raised = true;

        watcher.OnWinEvent(IntPtr.Zero, 0x0003, IntPtr.Zero, 0, 0, 0, 0);

        Assert.False(raised);
    }

    [Fact]
    public void OnWinEvent_SwallowsSubscriberException()
    {
        using var watcher = new ForegroundWindowWatcher();
        watcher.ForegroundWindowChanged += (_, _) => throw new InvalidOperationException("订阅方处理失败");

        // 异常若逃出原生回调帧会终止进程，这里必须在内部捕获隔离。
        watcher.OnWinEvent(IntPtr.Zero, 0x0003, new IntPtr(0x1234), 0, 0, 0, 0);
    }

    [Fact]
    public void OnWinEvent_AfterDispose_DoesNotRaise()
    {
        var watcher = new ForegroundWindowWatcher();
        bool raised = false;
        watcher.ForegroundWindowChanged += (_, _) => raised = true;
        watcher.Dispose();

        watcher.OnWinEvent(IntPtr.Zero, 0x0003, new IntPtr(0x1234), 0, 0, 0, 0);

        Assert.False(raised);
    }

    [Fact]
    public void OnWinEvent_LocationChange_ForwardsOnlyForegroundTopLevelWindow()
    {
        var foreground = new IntPtr(0x2222);
        using var watcher = new ForegroundWindowWatcher(() => foreground);
        var received = new List<IntPtr>();
        watcher.ForegroundLocationChanged += (_, e) => received.Add(e.Handle);

        // 非顶层窗口对象（光标、子控件）与后台窗口的几何变化应被过滤。
        watcher.OnWinEvent(IntPtr.Zero, 0x800B, foreground, -9, 0, 0, 0);
        watcher.OnWinEvent(IntPtr.Zero, 0x800B, foreground, 0, 1, 0, 0);
        watcher.OnWinEvent(IntPtr.Zero, 0x800B, new IntPtr(0x3333), 0, 0, 0, 0);
        watcher.OnWinEvent(IntPtr.Zero, 0x800B, foreground, 0, 0, 0, 0);

        Assert.Equal([foreground], received);
    }
}
