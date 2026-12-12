using Pawland.Native.Hosting;

namespace Pawland.Native.Tests;

/// <summary>
/// 单实例守卫的跨实例互斥、唤醒回调、废弃锁接管、释放重入与多通道隔离测试。
/// </summary>
public sealed class SingleInstanceGuardTests
{
    [Fact]
    public void Acquire_PrimarySucceeds_SecondarySignalsActivationAndPrimaryReacquiresAfterDispose()
    {
        (string mutexName, string eventName) = CreateIsolatedNames();

        using var signaled = new ManualResetEventSlim(false);
        using (SingleInstanceGuard primary = SingleInstanceGuard.Acquire(mutexName, eventName))
        {
            Assert.True(primary.IsPrimaryInstance);
            primary.ActivationRequested += (_, _) => signaled.Set();

            using SingleInstanceGuard secondary = SingleInstanceGuard.Acquire(mutexName, eventName);
            Assert.False(secondary.IsPrimaryInstance);
            Assert.True(signaled.Wait(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken));
        }

        using SingleInstanceGuard nextPrimary = SingleInstanceGuard.Acquire(mutexName, eventName);
        Assert.True(nextPrimary.IsPrimaryInstance);
    }

    [Fact]
    public void Acquire_DistinctChannelNames_DoNotInterfere()
    {
        (string releaseMutex, string releaseEvent) = CreateIsolatedNames();
        (string debugMutex, string debugEvent) = CreateIsolatedNames();

        using SingleInstanceGuard first = SingleInstanceGuard.Acquire(releaseMutex, releaseEvent);
        using SingleInstanceGuard second = SingleInstanceGuard.Acquire(debugMutex, debugEvent);

        Assert.True(first.IsPrimaryInstance);
        Assert.True(second.IsPrimaryInstance);
    }

    [Fact]
    public void Acquire_AbandonedMutex_RecoversPrimaryOwnership()
    {
        (string mutexName, string eventName) = CreateIsolatedNames();

        // 由外部句柄保活内核对象并让持锁线程不释放即退出，模拟前序进程异常退出后的废弃互斥锁。
        using var holder = new Mutex(initiallyOwned: false, mutexName);
        var abandoningThread = new Thread(() =>
        {
            using var abandoned = new Mutex(initiallyOwned: true, mutexName);
        });
        abandoningThread.Start();
        abandoningThread.Join();

        using SingleInstanceGuard recovered = SingleInstanceGuard.Acquire(mutexName, eventName);
        Assert.True(recovered.IsPrimaryInstance);
    }

    [Theory]
    [InlineData("", "Local\\Event")]
    [InlineData(" ", "Local\\Event")]
    [InlineData("Local\\Mutex", "")]
    [InlineData("Local\\Mutex", " ")]
    public void Acquire_RejectsEmptyOrWhitespaceNames(string mutexName, string eventName)
    {
        Assert.Throws<ArgumentException>(() => SingleInstanceGuard.Acquire(mutexName, eventName));
    }

    private static (string MutexName, string EventName) CreateIsolatedNames()
    {
        string token = Guid.NewGuid().ToString("N");
        return ($@"Local\Pawland.Tests.{token}.Mutex", $@"Local\Pawland.Tests.{token}.Activate");
    }
}
