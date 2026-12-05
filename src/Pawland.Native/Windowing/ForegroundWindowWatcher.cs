using System.Runtime.InteropServices;
using Pawland.Native.Interop;

namespace Pawland.Native.Windowing;

/// <summary>前台窗口切换事件的参数。</summary>
public sealed class ForegroundWindowEventArgs : EventArgs
{
    /// <summary>初始化前台窗口切换事件参数。</summary>
    /// <param name="handle">新的前台窗口句柄。</param>
    public ForegroundWindowEventArgs(IntPtr handle) => Handle = handle;

    /// <summary>新的前台窗口句柄。</summary>
    public IntPtr Handle { get; }
}

/// <summary>
/// 切窗监听：用 <c>SetWinEventHook(EVENT_SYSTEM_FOREGROUND)</c> 在进程外接收前台窗口变化，
/// 供灵动岛自动收起与全屏避让使用。
/// 钩子以 <c>WINEVENT_OUTOFCONTEXT</c> 注册，回调在本线程的消息循环上执行，
/// 因此必须在有消息泵的线程（WPF 的 UI 线程）创建并启动。使用完必须释放。
/// </summary>
public sealed class ForegroundWindowWatcher : IDisposable
{
    /// <summary>
    /// 原生回调签名 <c>WINEVENTPROC</c>。<c>OUTOFCONTEXT</c> 模式下由系统在安装线程上回调，
    /// 不注入目标进程消息队列。
    /// </summary>
    /// <param name="hook">钩子句柄。</param>
    /// <param name="eventType">事件类型。</param>
    /// <param name="hwnd">相关窗口。</param>
    /// <param name="idObject">对象标识。</param>
    /// <param name="idChild">子元素标识。</param>
    /// <param name="eventThread">产生事件的线程。</param>
    /// <param name="eventTime">事件时间戳。</param>
    private delegate void WinEventCallback(
        IntPtr hook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint eventThread,
        uint eventTime);

    // 必须用字段持有委托，否则托管对象会被回收、原生回调变成野指针。
    private readonly WinEventCallback _callback;
    private IntPtr _hook;
    private bool _disposed;

    /// <summary>创建监听器，此时尚未注册钩子，需调用 <see cref="Start"/>。</summary>
    public ForegroundWindowWatcher() => _callback = OnWinEvent;

    /// <summary>
    /// 前台窗口切换时触发。回调处在系统事件的同步路径上，订阅方只应做轻量转发
    /// （例如投递到 UI 线程），不要在此执行窗口操作或阻塞调用。
    /// </summary>
    public event EventHandler<ForegroundWindowEventArgs>? ForegroundWindowChanged;

    /// <summary>钩子是否已注册。</summary>
    public bool IsActive => _hook != IntPtr.Zero;

    /// <summary>
    /// 注册前台窗口钩子，跳过本进程自身窗口。重复调用返回当前状态。
    /// </summary>
    /// <returns>注册成功时返回 <see langword="true"/>。</returns>
    public unsafe bool Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_hook != IntPtr.Zero)
        {
            return true;
        }

        var callback = (delegate* unmanaged<IntPtr, uint, IntPtr, int, int, uint, uint, void>)
            Marshal.GetFunctionPointerForDelegate(_callback);

        _hook = WindowingInterop.SetWinEventHook(
            WindowingInterop.EVENT_SYSTEM_FOREGROUND,
            WindowingInterop.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero,
            callback,
            0,
            0,
            WindowingInterop.WINEVENT_OUTOFCONTEXT | WindowingInterop.WINEVENT_SKIPOWNPROCESS);

        return _hook != IntPtr.Zero;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Unhook();
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// 备用释放路径：调用方未调用 <see cref="Dispose"/> 时，实例被回收后托管 thunk 会随之释放，
    /// 而系统仍持有 <c>HWINEVENTHOOK</c>，下一次切窗回调就会跳到已释放的地址。
    /// 终结器线程上仅执行一次 <c>UnhookWinEvent</c>，不访问托管事件。
    /// </summary>
    ~ForegroundWindowWatcher() => Unhook();

    /// <summary>注销钩子（若有）；可重复调用。</summary>
    private void Unhook()
    {
        if (_hook == IntPtr.Zero)
        {
            return;
        }

        WindowingInterop.UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    /// <summary>原生回调：仅进行句柄校验与事件转发，不查询窗口或操作界面。</summary>
    /// <param name="hook">钩子句柄。</param>
    /// <param name="eventType">事件类型。</param>
    /// <param name="hwnd">新的前台窗口。</param>
    /// <param name="idObject">对象标识。</param>
    /// <param name="idChild">子元素标识。</param>
    /// <param name="eventThread">产生事件的线程。</param>
    /// <param name="eventTime">事件时间戳。</param>
    /// <remarks>对外开放到程序集内部，便于单元测试直接验证异常隔离与句柄过滤。</remarks>
    internal void OnWinEvent(
        IntPtr hook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint eventThread,
        uint eventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            ForegroundWindowChanged?.Invoke(this, new ForegroundWindowEventArgs(hwnd));
        }
        catch (Exception)
        {
            // 此处位于原生回调栈帧：托管异常穿过 delegate* unmanaged 边界会直接终止进程。
            // 单次通知失败不应导致整条桌面输入链路异常退出，因此捕获隔离后忽略。
        }
    }
}
