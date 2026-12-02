using System.Diagnostics;
using System.Windows.Threading;
using Pawland.Core.AiQuota;
using Pawland.Core.Settings;
using Pawland.Core.Weather;

namespace Pawland.App.Capsules;

/// <summary>
/// 胶囊的后台轮询宿主（ADR-0007）：用 <see cref="PeriodicTimer"/> 在后台判断「是否到期」并触发刷新，
/// 结果切回 UI 线程通知界面，全程不占用 UI 线程。
/// </summary>
/// <remarks>
/// <para>启动时先 <see cref="WeatherCapsuleService.RestoreFromCache"/> 与
/// <see cref="AiQuotaCapsuleService.RestoreFromCache"/> 立即展示上次数据，再按到期判定发起首次刷新。</para>
/// <para>两个胶囊各跑一条独立循环：任一开关关闭时只取消对应循环，另一条照常刷新；
/// 应用退出时统一取消 <see cref="CancellationTokenSource"/>，正在等待的定时器与在途请求一起退出。</para>
/// <para>轮询间隔固定 20 秒，真正的刷新节奏由服务自身的 <c>IsRefreshDue</c>（含失败退避）决定，
/// 这样改刷新间隔不需要重建定时器。</para>
/// </remarks>
internal sealed class CapsulePollingHost : IDisposable
{
    /// <summary>判定「是否到期」的轮询间隔。</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(20);

    private readonly PawlandSettings _settings;
    private readonly CapsuleComposition _composition;
    private readonly Dispatcher _dispatcher;
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>循环用的取消源：取消但不立即释放，避免在途等待拿到已释放的令牌。</summary>
    private readonly List<CancellationTokenSource> _loopSources = [];

    private WeatherCapsuleService _weather;
    private AiQuotaCapsuleService _quota;
    private string _weatherSignature;

    private CancellationTokenSource? _weatherLoop;
    private CancellationTokenSource? _quotaLoop;
    private Task? _weatherTask;
    private Task? _quotaTask;
    private int _inFlight;
    private bool _disposed;

    /// <param name="settings">已加载的配置，开关与数据源实时取值。</param>
    /// <param name="composition">组合根，提供凭据、HTTP 与两个服务的装配能力。</param>
    /// <param name="dispatcher">UI 线程调度器，用于把刷新结果切回界面。</param>
    public CapsulePollingHost(PawlandSettings settings, CapsuleComposition composition, Dispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentNullException.ThrowIfNull(dispatcher);

        _settings = settings;
        _composition = composition;
        _dispatcher = dispatcher;

        _weatherSignature = BuildWeatherSignature();
        _weather = composition.CreateWeatherService();
        _quota = composition.CreateAiQuotaService();
    }

    /// <summary>任一胶囊的数据或刷新状态变化后触发，已在 UI 线程上调起。</summary>
    public event EventHandler? Updated;

    /// <summary>刷新开始与结束时触发，供刷新按钮展示「刷新中」状态。</summary>
    public event EventHandler? RefreshStateChanged;

    /// <summary>当前天气服务。</summary>
    public WeatherCapsuleService Weather => _weather;

    /// <summary>当前额度服务。</summary>
    public AiQuotaCapsuleService Quota => _quota;

    /// <summary>是否有刷新正在进行。</summary>
    public bool IsRefreshing => Volatile.Read(ref _inFlight) > 0;

    /// <summary>启动轮询：先展示磁盘缓存，再按到期判定发起首次刷新。</summary>
    public void Start()
    {
        if (_disposed)
        {
            return;
        }

        _weather.RestoreFromCache();
        _quota.RestoreFromCache();
        PublishUpdated();
        UpdateLoops();
    }

    /// <summary>配置变化后重新应用：切换天气数据源时重建服务，并按开关启停对应的轮询循环。</summary>
    public void ApplySettings()
    {
        if (_disposed)
        {
            return;
        }

        if (RebuildWeatherServiceIfNeeded())
        {
            PublishUpdated();
        }

        UpdateLoops();
    }

    /// <summary>
    /// 手动刷新：只刷新已开启的胶囊，忽略刷新间隔。供展开卡片上的刷新按钮与设置保存后使用。
    /// </summary>
    /// <returns>刷新任务；两个胶囊都关闭时立即完成。</returns>
    public Task RefreshEnabledAsync() => RefreshAsync(CapsuleRefreshScope.All);

    /// <summary>
    /// 按范围刷新已开启的胶囊。设置页只在改动确实影响某个胶囊时才刷新它，
    /// 避免「改天气间隔」顺手连一次浏览器。
    /// </summary>
    /// <param name="scope">需要刷新的范围。</param>
    /// <returns>刷新任务；范围内没有已开启的胶囊时立即完成。</returns>
    public Task RefreshAsync(CapsuleRefreshScope scope)
    {
        if (_disposed || scope == CapsuleRefreshScope.None)
        {
            return Task.CompletedTask;
        }

        var tasks = new List<Task>(2);

        if (scope.HasFlag(CapsuleRefreshScope.Weather) && _settings.Island.WeatherCapsuleEnabled)
        {
            tasks.Add(RefreshWeatherAsync(force: true, _lifetime.Token));
        }

        if (scope.HasFlag(CapsuleRefreshScope.AiQuota) && _settings.Island.AiQuotaCapsuleEnabled)
        {
            tasks.Add(RefreshAiQuotaAsync(force: true, _lifetime.Token));
        }

        return tasks.Count == 0 ? Task.CompletedTask : Task.WhenAll(tasks);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // 先取消：定时器等待与在途请求都会立即返回，随后循环自然结束。
        _lifetime.Cancel();

        _weatherLoop = null;
        _quotaLoop = null;
        _weatherTask = null;
        _quotaTask = null;

        foreach (CancellationTokenSource source in _loopSources)
        {
            source.Dispose();
        }

        _loopSources.Clear();
        _lifetime.Dispose();
    }

    /// <summary>按开关启停两条轮询循环。</summary>
    private void UpdateLoops()
    {
        if (_settings.Island.WeatherCapsuleEnabled)
        {
            StartWeatherLoop();
        }
        else
        {
            StopLoop(ref _weatherLoop);
        }

        if (_settings.Island.AiQuotaCapsuleEnabled)
        {
            StartQuotaLoop();
        }
        else
        {
            StopLoop(ref _quotaLoop);
        }
    }

    /// <summary>天气数据源或 Host 变化时重建服务，并按新配置预填缓存。</summary>
    /// <returns>确实重建过服务时为 <see langword="true"/>。</returns>
    private bool RebuildWeatherServiceIfNeeded()
    {
        string signature = BuildWeatherSignature();
        if (string.Equals(signature, _weatherSignature, StringComparison.Ordinal))
        {
            return false;
        }

        _weatherSignature = signature;
        _weather = _composition.CreateWeatherService();
        _weather.RestoreFromCache();
        return true;
    }

    /// <summary>天气服务的重建判据：数据源与专属 Host 共同决定实现类。</summary>
    private string BuildWeatherSignature()
    {
        WeatherSettings weather = _settings.Island.Weather;
        return string.Concat(weather.Provider.ToString(), "|", weather.QWeatherHost);
    }

    private void StartWeatherLoop()
    {
        if (_weatherTask is { IsCompleted: false })
        {
            return;
        }

        CancellationTokenSource source = CreateLoopSource();
        _weatherLoop = source;
        _weatherTask = Task.Run(() => RunWeatherLoopAsync(source.Token), CancellationToken.None);
    }

    private void StartQuotaLoop()
    {
        if (_quotaTask is { IsCompleted: false })
        {
            return;
        }

        CancellationTokenSource source = CreateLoopSource();
        _quotaLoop = source;
        _quotaTask = Task.Run(() => RunQuotaLoopAsync(source.Token), CancellationToken.None);
    }

    private CancellationTokenSource CreateLoopSource()
    {
        CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _loopSources.Add(source);
        return source;
    }

    /// <summary>取消一条循环。取消源延迟到宿主释放时统一回收，避免在途等待拿到已释放的令牌。</summary>
    /// <param name="loop">循环的取消源，可以为 <see langword="null"/>。</param>
    private static void StopLoop(ref CancellationTokenSource? loop)
    {
        loop?.Cancel();
        loop = null;
    }

    private async Task RunWeatherLoopAsync(CancellationToken token)
    {
        try
        {
            if (_weather.IsRefreshDue(DateTimeOffset.Now))
            {
                await RefreshWeatherAsync(force: false, token).ConfigureAwait(false);
            }

            using var timer = new PeriodicTimer(PollInterval);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (!_settings.Island.WeatherCapsuleEnabled || !_weather.IsRefreshDue(DateTimeOffset.Now))
                {
                    continue;
                }

                await RefreshWeatherAsync(force: false, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 退出或关闭胶囊时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 后台线程上的未捕获异常会结束进程，这里必须兜住；失败信息已经在服务层转成界面状态。
            Debug.WriteLine($"天气轮询异常：{ex.Message}");
        }
    }

    private async Task RunQuotaLoopAsync(CancellationToken token)
    {
        try
        {
            if (_quota.IsRefreshDue(DateTimeOffset.Now))
            {
                await RefreshAiQuotaAsync(force: false, token).ConfigureAwait(false);
            }

            using var timer = new PeriodicTimer(PollInterval);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                if (!_settings.Island.AiQuotaCapsuleEnabled || !_quota.IsRefreshDue(DateTimeOffset.Now))
                {
                    continue;
                }

                await RefreshAiQuotaAsync(force: false, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 退出或关闭胶囊时的正常取消。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"AI 额度轮询异常：{ex.Message}");
        }
    }

    /// <summary>刷新一次天气，任何异常都收敛在这里，不影响轮询循环与界面。</summary>
    /// <param name="force">是否忽略刷新间隔。</param>
    /// <param name="token">取消令牌。</param>
    private async Task RefreshWeatherAsync(bool force, CancellationToken token)
    {
        WeatherCapsuleService service = _weather;
        BeginRefresh();

        try
        {
            await service.RefreshAsync(force, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消由调用方决定，不当作失败。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"天气刷新失败：{ex.Message}");
        }
        finally
        {
            EndRefresh();
            PublishUpdated();
        }
    }

    /// <summary>刷新一次 AI 额度，单源故障已由服务层隔离。</summary>
    /// <param name="force">是否忽略刷新间隔。</param>
    /// <param name="token">取消令牌。</param>
    private async Task RefreshAiQuotaAsync(bool force, CancellationToken token)
    {
        AiQuotaCapsuleService service = _quota;
        BeginRefresh();

        try
        {
            await service.RefreshAsync(force, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 取消由调用方决定，不当作失败。
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Debug.WriteLine($"AI 额度刷新失败：{ex.Message}");
        }
        finally
        {
            EndRefresh();
            PublishUpdated();
        }
    }

    private void BeginRefresh()
    {
        if (Interlocked.Increment(ref _inFlight) == 1)
        {
            PublishRefreshState();
        }
    }

    private void EndRefresh()
    {
        if (Interlocked.Decrement(ref _inFlight) == 0)
        {
            PublishRefreshState();
        }
    }

    /// <summary>把「有数据更新」投递到 UI 线程；重复投递由界面侧按最新快照重绘，不做增量。</summary>
    private void PublishUpdated()
    {
        if (_disposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _dispatcher.BeginInvoke(OnUpdated, DispatcherPriority.Background);
    }

    private void OnUpdated()
    {
        if (!_disposed)
        {
            Updated?.Invoke(this, EventArgs.Empty);
        }
    }

    private void PublishRefreshState()
    {
        if (_disposed || _dispatcher.HasShutdownStarted)
        {
            return;
        }

        _dispatcher.BeginInvoke(OnRefreshStateChanged, DispatcherPriority.Background);
    }

    private void OnRefreshStateChanged()
    {
        if (!_disposed)
        {
            RefreshStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
