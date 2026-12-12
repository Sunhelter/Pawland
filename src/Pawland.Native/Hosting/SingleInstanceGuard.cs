using System.Collections.Concurrent;

namespace Pawland.Native.Hosting;

/// <summary>
/// 单实例进程守卫与唤醒信号
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private static readonly ConcurrentDictionary<string, int> OwnedThreads = new(StringComparer.Ordinal);

    private readonly Mutex? _mutex;
    private readonly EventWaitHandle? _activationEvent;
    private readonly RegisteredWaitHandle? _waitHandle;
    private readonly string? _mutexName;
    private readonly int _ownerThreadId;
    private readonly bool _ownsMutex;

    private int _disposed;

    private SingleInstanceGuard()
    {
    }

    private SingleInstanceGuard(
        Mutex mutex,
        EventWaitHandle activationEvent,
        string mutexName,
        int ownerThreadId)
    {
        _mutex = mutex;
        _activationEvent = activationEvent;
        _mutexName = mutexName;
        _ownerThreadId = ownerThreadId;
        _ownsMutex = true;

        _waitHandle = ThreadPool.RegisterWaitForSingleObject(
            _activationEvent,
            static (state, timedOut) =>
            {
                if (!timedOut && state is SingleInstanceGuard guard)
                {
                    guard.OnActivationSignaled();
                }
            },
            this,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    /// <summary>
    /// 收到次实例唤醒信号
    /// </summary>
    public event EventHandler? ActivationRequested;

    public bool IsPrimaryInstance => _ownsMutex;

    /// <summary>
    /// 尝试获取首实例锁并在冲突时唤醒已有实例
    /// </summary>
    public static SingleInstanceGuard Acquire(string mutexName, string activationEventName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mutexName);
        ArgumentException.ThrowIfNullOrWhiteSpace(activationEventName);

        int ownerThreadId = Environment.CurrentManagedThreadId;
        var mutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        bool ownsMutex = createdNew;

        if (!ownsMutex)
        {
            // 同线程重入会让 WaitOne(0) 返回 true，先排除本线程已持有的同通道守卫。
            bool heldOnCurrentThread = OwnedThreads.TryGetValue(mutexName, out int heldThreadId)
                && heldThreadId == ownerThreadId;

            if (!heldOnCurrentThread)
            {
                try
                {
                    ownsMutex = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    ownsMutex = true;
                }
            }
        }

        if (!ownsMutex)
        {
            mutex.Dispose();
            TrySignalActivation(activationEventName);
            return new SingleInstanceGuard();
        }

        OwnedThreads[mutexName] = ownerThreadId;

        EventWaitHandle? activationEvent = null;
        try
        {
            activationEvent = new EventWaitHandle(
                initialState: false,
                EventResetMode.AutoReset,
                activationEventName);

            return new SingleInstanceGuard(mutex, activationEvent, mutexName, ownerThreadId);
        }
        catch
        {
            activationEvent?.Dispose();
            OwnedThreads.TryRemove(new KeyValuePair<string, int>(mutexName, ownerThreadId));
            ReleaseAndDisposeMutex(mutex, ownerThreadId);
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_waitHandle is not null)
        {
            using var unregistered = new ManualResetEvent(false);
            if (_waitHandle.Unregister(unregistered))
            {
                unregistered.WaitOne(TimeSpan.FromSeconds(1));
            }
        }

        _activationEvent?.Dispose();

        if (_mutexName is not null)
        {
            OwnedThreads.TryRemove(new KeyValuePair<string, int>(_mutexName, _ownerThreadId));
        }

        if (_mutex is not null && _ownsMutex)
        {
            ReleaseAndDisposeMutex(_mutex, _ownerThreadId);
        }
    }

    private void OnActivationSignaled()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        ActivationRequested?.Invoke(this, EventArgs.Empty);
    }

    private static void TrySignalActivation(string activationEventName)
    {
        try
        {
            using var activationEvent = new EventWaitHandle(
                initialState: false,
                EventResetMode.AutoReset,
                activationEventName);
            activationEvent.Set();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            // 唤醒信号发送失败时不阻塞次实例退出。
        }
    }

    private static void ReleaseAndDisposeMutex(Mutex mutex, int ownerThreadId)
    {
        if (Environment.CurrentManagedThreadId == ownerThreadId)
        {
            try
            {
                mutex.ReleaseMutex();
            }
            catch (Exception ex) when (ex is ApplicationException or ObjectDisposedException)
            {
                // 非持有线程或句柄已关闭时忽略，由 Dispose 释放内核句柄。
            }
        }

        mutex.Dispose();
    }
}
