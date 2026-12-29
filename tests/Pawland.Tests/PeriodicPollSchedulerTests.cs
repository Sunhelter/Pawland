using System.Collections.Concurrent;
using Pawland.Core.Capsules;

namespace Pawland.Tests;

/// <summary>
/// 统一节拍轮询调度器测试
/// </summary>
public sealed class PeriodicPollSchedulerTests
{
    private static readonly TimeSpan FastTick = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public void Constructor_AndRegister_ValidateArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PeriodicPollScheduler(TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PeriodicPollScheduler(TimeSpan.FromMilliseconds(-1)));

        using var scheduler = new PeriodicPollScheduler(FastTick);

        Assert.Throws<ArgumentNullException>(() => scheduler.Register(null!, () => true, () => true, _ => Task.CompletedTask));
        Assert.Throws<ArgumentException>(() => scheduler.Register("   ", () => true, () => true, _ => Task.CompletedTask));
        Assert.Throws<ArgumentNullException>(() => scheduler.Register("a", null!, () => true, _ => Task.CompletedTask));
        Assert.Throws<ArgumentNullException>(() => scheduler.Register("a", () => true, null!, _ => Task.CompletedTask));
        Assert.Throws<ArgumentNullException>(() => scheduler.Register("a", () => true, () => true, null!));
    }

    [Fact]
    public void SyncState_WhenNoEntryEnabled_DoesNotStartLoop()
    {
        int calls = 0;
        using var scheduler = new PeriodicPollScheduler(FastTick);
        scheduler.Register(
            "disabled",
            () => false,
            () => true,
            _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.CompletedTask;
            });

        scheduler.SyncState(true);

        Assert.False(scheduler.IsRunning);
        Assert.Equal(0, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task SyncState_DispatchesImmediatelyAndStopsWhenAllEntriesDisabled()
    {
        bool enabled = true;
        bool due = true;
        var executed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var scheduler = new PeriodicPollScheduler(FastTick);
        scheduler.Register(
            "task-a",
            () => Volatile.Read(ref enabled),
            () => Volatile.Read(ref due),
            _ =>
            {
                Volatile.Write(ref due, false);
                executed.TrySetResult();
                return Task.CompletedTask;
            });

        scheduler.SyncState(true);
        Assert.True(scheduler.IsRunning);

        await executed.Task.WaitAsync(WaitTimeout, TestRuntime.Token);

        Volatile.Write(ref enabled, false);
        scheduler.SyncState(true);

        Assert.False(scheduler.IsRunning);
    }

    [Fact]
    public async Task Loop_AutoStopsOnNextTick_WhenAllEntriesBecomeDisabledWithoutSyncState()
    {
        bool enabled = true;
        bool due = true;
        var firstRun = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var scheduler = new PeriodicPollScheduler(FastTick);
        scheduler.Register(
            "task-a",
            () => Volatile.Read(ref enabled),
            () => Volatile.Read(ref due),
            _ =>
            {
                Volatile.Write(ref due, false);
                firstRun.TrySetResult();
                return Task.CompletedTask;
            });

        scheduler.SyncState(true);
        await firstRun.Task.WaitAsync(WaitTimeout, TestRuntime.Token);

        Volatile.Write(ref enabled, false);

        await WaitUntilAsync(() => !scheduler.IsRunning, WaitTimeout);
        Assert.False(scheduler.IsRunning);
    }

    [Fact]
    public async Task BlockingEntry_DoesNotBlockOtherEntries()
    {
        var taskAStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTaskA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var taskBReachedTarget = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int taskBCount = 0;

        using var scheduler = new PeriodicPollScheduler(FastTick);
        scheduler.Register(
            "slow-a",
            () => true,
            () => true,
            async token =>
            {
                taskAStarted.TrySetResult();
                await releaseTaskA.Task.WaitAsync(token).ConfigureAwait(false);
            });
        scheduler.Register(
            "fast-b",
            () => true,
            () => true,
            _ =>
            {
                if (Interlocked.Increment(ref taskBCount) >= 3)
                {
                    taskBReachedTarget.TrySetResult();
                }

                return Task.CompletedTask;
            });

        scheduler.SyncState(true);

        await taskAStarted.Task.WaitAsync(WaitTimeout, TestRuntime.Token);
        await taskBReachedTarget.Task.WaitAsync(WaitTimeout, TestRuntime.Token);

        Assert.True(Volatile.Read(ref taskBCount) >= 3);

        releaseTaskA.TrySetResult();
        scheduler.SyncState(false);
    }

    [Fact]
    public async Task InFlightEntry_DoesNotReenterAcrossTicks()
    {
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int entryCalls = 0;
        int heartbeatTicks = 0;
        var observedMultipleTicks = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        using var scheduler = new PeriodicPollScheduler(FastTick);
        scheduler.Register(
            "single-flight",
            () => true,
            () => true,
            async token =>
            {
                int current = Interlocked.Increment(ref entryCalls);
                if (current == 1)
                {
                    firstStarted.TrySetResult();
                    await releaseFirst.Task.WaitAsync(token).ConfigureAwait(false);
                }
                else
                {
                    secondStarted.TrySetResult();
                }
            });
        scheduler.Register(
            "heartbeat",
            () => true,
            () => true,
            _ =>
            {
                if (Interlocked.Increment(ref heartbeatTicks) >= 4)
                {
                    observedMultipleTicks.TrySetResult();
                }

                return Task.CompletedTask;
            });

        scheduler.SyncState(true);

        await firstStarted.Task.WaitAsync(WaitTimeout, TestRuntime.Token);
        await observedMultipleTicks.Task.WaitAsync(WaitTimeout, TestRuntime.Token);

        // 经历多拍后，未完成的任务不得重入。
        Assert.Equal(1, Volatile.Read(ref entryCalls));

        releaseFirst.TrySetResult();
        await secondStarted.Task.WaitAsync(WaitTimeout, TestRuntime.Token);
        Assert.True(Volatile.Read(ref entryCalls) >= 2);
    }

    [Fact]
    public async Task ThrowingEntry_InvokesOnErrorAndDoesNotBreakOtherEntriesOrNextTicks()
    {
        var errors = new ConcurrentQueue<(string Name, Exception Exception)>();
        var firstErrorRecorded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var faultyRecovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthyRanMultipleTimes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int faultyCalls = 0;
        int healthyCalls = 0;

        using var scheduler = new PeriodicPollScheduler(
            FastTick,
            (name, ex) =>
            {
                errors.Enqueue((name, ex));
                firstErrorRecorded.TrySetResult();
            });

        scheduler.Register(
            "faulty",
            () => true,
            () => true,
            _ =>
            {
                int call = Interlocked.Increment(ref faultyCalls);
                if (call == 1)
                {
                    throw new InvalidOperationException("模拟故障。");
                }

                faultyRecovered.TrySetResult();
                return Task.CompletedTask;
            });

        scheduler.Register(
            "healthy",
            () => true,
            () => true,
            _ =>
            {
                if (Interlocked.Increment(ref healthyCalls) >= 2)
                {
                    healthyRanMultipleTimes.TrySetResult();
                }

                return Task.CompletedTask;
            });

        scheduler.SyncState(true);

        await firstErrorRecorded.Task.WaitAsync(WaitTimeout, TestRuntime.Token);
        await faultyRecovered.Task.WaitAsync(WaitTimeout, TestRuntime.Token);
        await healthyRanMultipleTimes.Task.WaitAsync(WaitTimeout, TestRuntime.Token);

        Assert.True(errors.TryDequeue(out (string Name, Exception Exception) recorded));
        Assert.Equal("faulty", recorded.Name);
        Assert.IsType<InvalidOperationException>(recorded.Exception);
        Assert.True(Volatile.Read(ref healthyCalls) >= 2);
    }

    [Fact]
    public async Task Dispose_IsIdempotentAndCancelsRunningLoop()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var scheduler = new PeriodicPollScheduler(FastTick);
        scheduler.Register(
            "cancellable",
            () => true,
            () => true,
            async token =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    canceled.TrySetResult();
                    throw;
                }
            });

        scheduler.SyncState(true);
        await started.Task.WaitAsync(WaitTimeout, TestRuntime.Token);

        scheduler.Dispose();
        scheduler.Dispose();

        await canceled.Task.WaitAsync(WaitTimeout, TestRuntime.Token);
        Assert.False(scheduler.IsRunning);

        scheduler.SyncState(true);
        Assert.False(scheduler.IsRunning);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;

        while (!condition())
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                Assert.Fail("等待条件在超时时间内未满足。");
            }

            await Task.Delay(10, TestRuntime.Token).ConfigureAwait(false);
        }
    }
}
