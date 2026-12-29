namespace Pawland.Core.Capsules;

/// <summary>
/// 统一节拍轮询调度器
/// </summary>
public sealed class PeriodicPollScheduler : IDisposable
{
    private readonly Lock _gate = new();
    private readonly List<PollEntry> _entries = [];
    private readonly TimeSpan _tickInterval;
    private readonly Action<string, Exception>? _onError;

    private CancellationTokenSource? _loopCts;
    private Task? _loopTask;
    private long _syncVersion;
    private bool _disposed;

    public PeriodicPollScheduler(TimeSpan tickInterval, Action<string, Exception>? onError = null)
    {
        if (tickInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(tickInterval), tickInterval, "节拍间隔必须大于 0。");
        }

        _tickInterval = tickInterval;
        _onError = onError;
    }

    public bool IsRunning
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && _loopCts is not null && _loopTask is { IsCompleted: false };
            }
        }
    }

    /// <summary>
    /// 注册具名轮询条目
    /// </summary>
    public void Register(
        string name,
        Func<bool> isEnabled,
        Func<bool> isDue,
        Func<CancellationToken, Task> execute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(isEnabled);
        ArgumentNullException.ThrowIfNull(isDue);
        ArgumentNullException.ThrowIfNull(execute);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _entries.Add(new PollEntry(name, isEnabled, isDue, execute));
        }
    }

    /// <summary>
    /// 按活跃状态同步节拍循环
    /// </summary>
    public void SyncState(bool active)
    {
        if (Volatile.Read(ref _disposed))
        {
            return;
        }

        bool shouldRun = active && HasAnyEnabledEntry();
        CancellationTokenSource? obsolete = null;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (shouldRun)
            {
                _syncVersion++;

                if (_loopCts is null || _loopTask is not { IsCompleted: false })
                {
                    obsolete = _loopCts;
                    CancellationTokenSource next = new();
                    _loopCts = next;
                    _loopTask = RunLoopAsync(next);
                }
            }
            else
            {
                obsolete = _loopCts;
                _loopCts = null;
                _loopTask = null;
            }
        }

        CancelAndDispose(obsolete);
    }

    public void Dispose()
    {
        CancellationTokenSource? obsolete;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            obsolete = _loopCts;
            _loopCts = null;
            _loopTask = null;
        }

        CancelAndDispose(obsolete);
    }

    private bool HasAnyEnabledEntry()
    {
        PollEntry[] snapshot = SnapshotEntries();

        foreach (PollEntry entry in snapshot)
        {
            try
            {
                if (entry.IsEnabled())
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _onError?.Invoke(entry.Name, ex);
            }
        }

        return false;
    }

    private PollEntry[] SnapshotEntries()
    {
        lock (_gate)
        {
            if (_disposed || _entries.Count == 0)
            {
                return [];
            }

            return [.. _entries];
        }
    }

    private Task RunLoopAsync(CancellationTokenSource cts)
    {
        CancellationToken token = cts.Token;

        return Task.Run(
            async () =>
            {
                try
                {
                    if (!ShouldContinueAfterDispatch(cts, token))
                    {
                        return;
                    }

                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    using var timer = new PeriodicTimer(_tickInterval);
                    using CancellationTokenRegistration _ = token.Register(
                        static state => ((PeriodicTimer)state!).Dispose(),
                        timer);

                    while (await timer.WaitForNextTickAsync(CancellationToken.None).ConfigureAwait(false))
                    {
                        if (token.IsCancellationRequested || !ShouldContinueAfterDispatch(cts, token))
                        {
                            break;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // 隐藏、关闭或释放时的正常取消。
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _onError?.Invoke("scheduler/loop", ex);
                }
                finally
                {
                    CancellationTokenSource? selfToDispose = null;

                    lock (_gate)
                    {
                        if (ReferenceEquals(_loopCts, cts))
                        {
                            selfToDispose = _loopCts;
                            _loopCts = null;
                            _loopTask = null;
                        }
                    }

                    CancelAndDispose(selfToDispose);
                }
            },
            CancellationToken.None);
    }

    private bool ShouldContinueAfterDispatch(CancellationTokenSource cts, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            long version = Volatile.Read(ref _syncVersion);
            if (DispatchDueTasks(token))
            {
                return true;
            }

            // 派发期间若外部重新调用了 SyncState(true)，重扫一次避免误停表。
            if (Volatile.Read(ref _syncVersion) == version)
            {
                return false;
            }

            lock (_gate)
            {
                if (_disposed || !ReferenceEquals(_loopCts, cts))
                {
                    return false;
                }
            }
        }

        return false;
    }

    private bool DispatchDueTasks(CancellationToken token)
    {
        PollEntry[] snapshot = SnapshotEntries();
        if (snapshot.Length == 0)
        {
            return false;
        }

        bool anyEnabled = false;

        foreach (PollEntry entry in snapshot)
        {
            if (token.IsCancellationRequested)
            {
                return anyEnabled;
            }

            bool enabled;
            try
            {
                enabled = entry.IsEnabled();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _onError?.Invoke(entry.Name, ex);
                continue;
            }

            if (!enabled)
            {
                continue;
            }

            anyEnabled = true;

            bool due;
            try
            {
                due = entry.IsDue();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _onError?.Invoke(entry.Name, ex);
                continue;
            }

            if (!due)
            {
                continue;
            }

            if (Interlocked.CompareExchange(ref entry.InFlight, 1, 0) != 0)
            {
                continue;
            }

            _ = ExecuteEntryAsync(entry, token);
        }

        return anyEnabled;
    }

    private Task ExecuteEntryAsync(PollEntry entry, CancellationToken token)
        => Task.Run(
            async () =>
            {
                try
                {
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    await entry.Execute(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // 取消由调度生命周期触发，不按异常处理。
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _onError?.Invoke(entry.Name, ex);
                }
                finally
                {
                    Volatile.Write(ref entry.InFlight, 0);
                }
            },
            CancellationToken.None);

    private static void CancelAndDispose(CancellationTokenSource? source)
    {
        if (source is null)
        {
            return;
        }

        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 取消源已由其他路径释放，忽略即可。
        }

        source.Dispose();
    }

    private sealed class PollEntry(
        string name,
        Func<bool> isEnabled,
        Func<bool> isDue,
        Func<CancellationToken, Task> execute)
    {
        public string Name { get; } = name;

        public Func<bool> IsEnabled { get; } = isEnabled;

        public Func<bool> IsDue { get; } = isDue;

        public Func<CancellationToken, Task> Execute { get; } = execute;

        public int InFlight;
    }
}
