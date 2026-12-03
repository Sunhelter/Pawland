using Pawland.Core.AiQuota.Cdp;
using Pawland.Core.AiQuota.Providers;
using Pawland.Core.Capsules;
using Pawland.Core.Diagnostics;
using Pawland.Core.Settings;

namespace Pawland.Core.AiQuota;

/// <summary>
/// 「添加账号」专用的一次性浏览器连接（ADR-0007）：探测调试端点、连一次 CDP、让来源读取页面
/// 上的会话并写入凭据存储，然后立刻断开。
/// </summary>
/// <remarks>
/// <para>整个应用只有这里会探测 <c>DevToolsActivePort</c> 并建立 CDP 连接，且只由设置窗口的
/// 「添加账号」弹窗在用户点「从浏览器连接并保存」时调用，因此刷新与定时轮询永远不会弹授权。</para>
/// <para>连接只做一次：读会话、尽力取一次额度；采集页面没开时在同一个浏览器里新开一次再取，随后立即释放，
/// 不在后台保留任何浏览器连接。</para>
/// </remarks>
public sealed class AiQuotaSessionConnector
{
    /// <summary>连接浏览器调试端口的超时上限，握手卡住时不至于让弹窗一直转圈。</summary>
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    /// <summary>单次连接与采集的总超时上限。</summary>
    public static readonly TimeSpan DefaultSourceTimeout = TimeSpan.FromSeconds(30);

    private readonly AiQuotaSettings _settings;
    private readonly IReadOnlyList<IAiQuotaProvider> _providers;
    private readonly IChromiumEndpointResolver? _resolver;
    private readonly Func<Uri, IChromiumCdpClient> _clientFactory;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _sourceTimeout;
    private readonly Log? _diagnostics;

    /// <param name="settings">AI 额度配置，读取时实时取值。</param>
    /// <param name="providers">已注册的来源实现。</param>
    /// <param name="endpointResolver">浏览器调试端点解析器；为 <see langword="null"/> 时只能给出失败原因。</param>
    /// <param name="cdpClientFactory">CDP 客户端工厂，默认创建 <see cref="WebSocketCdpClient"/>。</param>
    /// <param name="clock">取当前时间的委托，便于测试。</param>
    /// <param name="sourceTimeout">连接与采集的总超时，默认 30 秒。</param>
    /// <param name="diagnostics">日志；为 <see langword="null"/> 时只把原因交给界面。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sourceTimeout"/> 不是正数。</exception>
    public AiQuotaSessionConnector(
        AiQuotaSettings settings,
        IEnumerable<IAiQuotaProvider> providers,
        IChromiumEndpointResolver? endpointResolver = null,
        Func<Uri, IChromiumCdpClient>? cdpClientFactory = null,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? sourceTimeout = null,
        Log? diagnostics = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(providers);

        TimeSpan timeout = sourceTimeout ?? DefaultSourceTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(sourceTimeout), timeout, "连接超时必须大于 0。");
        }

        _settings = settings;
        _providers = [.. providers];
        _resolver = endpointResolver;
        _clientFactory = cdpClientFactory ?? (uri => new WebSocketCdpClient(uri));
        _clock = clock ?? (() => DateTimeOffset.Now);
        _sourceTimeout = timeout;
        _diagnostics = diagnostics;
    }

    /// <summary>
    /// 连一次浏览器，让指定来源读取页面会话并立刻取一次额度。
    /// </summary>
    /// <param name="kind">要连接（或续期）的来源。</param>
    /// <param name="notifyUsagePageOpening">
    /// 浏览器里没有该来源的采集页面、首次采集因此失败时回调一次，供弹窗提示「正在补开页面」。
    /// 页面由连接器自己在调试浏览器里新开，不需要宿主去启动浏览器。
    /// </param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>该来源的快照；来源未注册时为 <see langword="null"/>，连接失败时返回带原因的失败快照。</returns>
    public async Task<AiQuotaSnapshot?> ConnectAsync(
        AiQuotaProviderKind kind,
        Action? notifyUsagePageOpening = null,
        CancellationToken cancellationToken = default)
    {
        IAiQuotaProvider? provider = null;
        foreach (IAiQuotaProvider candidate in _providers)
        {
            if (candidate.Kind == kind)
            {
                provider = candidate;
                break;
            }
        }

        if (provider is null)
        {
            return null;
        }

        LogDebug(kind, "start", "开始连接浏览器");

        DateTimeOffset now = _clock();

        if (_resolver is null)
        {
            LogFailure(kind, "未配置浏览器远程调试端点，无法连接浏览器。");
            return Failure(provider, now, "未配置浏览器远程调试端点，无法连接浏览器。");
        }

        ChromiumEndpointResult endpoint;
        try
        {
            endpoint = _resolver.Resolve();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure(kind, "endpoint", ex);
            return Failure(provider, now, "探测浏览器远程调试端口时出错，请确认浏览器仍在运行后重试。");
        }

        if (!endpoint.Succeeded || endpoint.WebSocketUri is not Uri uri)
        {
            LogFailure(kind, endpoint.ErrorMessage);
            return Failure(provider, now, endpoint.ErrorMessage);
        }

        IChromiumCdpClient? client = null;
        try
        {
            client = _clientFactory(uri);

            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(_sourceTimeout);

            using (var connectSource = CancellationTokenSource.CreateLinkedTokenSource(timeoutSource.Token))
            {
                connectSource.CancelAfter(ConnectTimeout);

                try
                {
                    await client.ConnectAsync(connectSource.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    LogFailure(kind, $"连接浏览器调试端口（{uri.Port}）超时。");
                    return Failure(provider, now, $"连接浏览器调试端口（{uri.Port}）超时，请确认浏览器仍在运行。");
                }
            }

            var context = new AiQuotaFetchContext(
                _settings,
                client,
                string.Empty,
                _clock,
                cdpFactory: null,
                allowInteractiveBrowserConnect: true);

            // 采集页面没开时先按「没读到页面」失败一次，再补开页面重试一次；已经开着页面就不打扰。
            bool canOpenUsagePage = SupportsUsagePage(kind);

            bool pageIsOpen = canOpenUsagePage
                && await HasUsagePageAsync(client, kind, timeoutSource.Token).ConfigureAwait(false);

            LogDebug(kind, "page", $"pageIsOpen={pageIsOpen} canOpen={canOpenUsagePage}");

            AiQuotaSnapshot? snapshot = await provider
                .FetchAsync(context, timeoutSource.Token)
                .ConfigureAwait(false);

            if (canOpenUsagePage && !pageIsOpen && snapshot?.Succeeded != true)
            {
                notifyUsagePageOpening?.Invoke();

                bool opened = await OpenUsagePageAndWaitAsync(client, kind, timeoutSource.Token)
                    .ConfigureAwait(false);

                if (opened)
                {
                    snapshot = await provider
                        .FetchAsync(context, timeoutSource.Token)
                        .ConfigureAwait(false);
                }
                else
                {
                    LogFailure(kind, "采集页面没打开，无法从页面读取会话。");
                }
            }

            AiQuotaSnapshot result = snapshot
                ?? Failure(provider, now, $"{provider.DisplayName} 没有返回额度数据，请稍后重试。");

            if (!result.Succeeded)
            {
                LogFailure(kind, result.ErrorMessage ?? $"{provider.DisplayName} 连接失败。");
            }
            else
            {
                LogDebug(kind, "done", $"成功，额度窗口 {result.Windows.Count} 个");
            }

            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            LogFailure(kind, $"连接 {provider.DisplayName} 超时。");
            return Failure(provider, now, $"{provider.DisplayName} 连接超时，请稍后重试。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure(kind, "browser", ex);
            return Failure(provider, now, $"无法连接浏览器（端口 {uri.Port}）：{ex.Message}");
        }
        finally
        {
            if (client is not null)
            {
                await DisposeClientQuietlyAsync(client).ConfigureAwait(false);
            }
        }
    }

    /// <summary>写一条 Debug 级别的过程日志，用于还原连接步骤。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <param name="scope">作用域后缀，例如 <c>page</c>。</param>
    /// <param name="message">过程说明。</param>
    private void LogDebug(AiQuotaProviderKind kind, string scope, string message)
        => _diagnostics?.Write(
            _clock(),
            LogLevel.Debug,
            string.Concat("quota/connect/", kind, "/", scope),
            message);

    /// <summary>把连接阶段的失败写进日志，便于反馈时定位；不记录任何凭据。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <param name="message">失败原因。</param>
    /// <remarks>连接是用户显式操作，失败按 Error 记录，默认的 Error 级别也能看到。</remarks>
    private void LogFailure(AiQuotaProviderKind kind, string message)
        => _diagnostics?.Write(_clock(), LogLevel.Error, string.Concat("quota/connect/", kind), message);

    /// <summary>记录带堆栈的连接失败。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <param name="scope">作用域后缀，例如 <c>endpoint</c>。</param>
    /// <param name="exception">捕获到的异常。</param>
    private void LogFailure(AiQuotaProviderKind kind, string scope, Exception exception)
        => _diagnostics?.Write(
            _clock(),
            LogLevel.Error,
            string.Concat("quota/connect/", kind, "/", scope),
            exception);

    /// <summary>该来源的采集页面地址，弹窗的「打开采集页面」与自动补开共用这一份。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>采集页面地址；未定义的来源退回 WorkBuddy 首页。</returns>
    public static string UsagePageUrlOf(AiQuotaProviderKind kind) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => GeminiWebQuotaProvider.UsagePageUrl,
        AiQuotaProviderKind.AntigravityWeb => AntigravityWebQuotaProvider.RemotePageUrl,
        AiQuotaProviderKind.WorkBuddy => WorkBuddyQuotaProvider.UsagePageUrl,
        AiQuotaProviderKind.DeepSeekWeb => DeepSeekWebQuotaProvider.UsagePageUrl,
        _ => WorkBuddyQuotaProvider.DefaultSiteUrl,
    };

    /// <summary>
    /// 在调试浏览器里打开该来源的采集页面，供弹窗的「打开采集页面」按钮使用。
    /// </summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面已在新标签页打开时为 <see langword="true"/>；没有端点或连接失败时为 <see langword="false"/>。</returns>
    public async Task<bool> TryOpenUsagePageAsync(
        AiQuotaProviderKind kind,
        CancellationToken cancellationToken = default)
    {
        if (_resolver is null || !SupportsUsagePage(kind))
        {
            return false;
        }

        try
        {
            ChromiumEndpointResult endpoint = _resolver.Resolve();
            if (!endpoint.Succeeded || endpoint.WebSocketUri is not Uri uri)
            {
                return false;
            }

            await using IChromiumCdpClient client = _clientFactory(uri);

            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(ConnectTimeout);

            await client.ConnectAsync(timeoutSource.Token).ConfigureAwait(false);

            return await client
                .OpenPageAsync(UsagePageUrlOf(kind), timeoutSource.Token)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }

    /// <summary>
    /// 让调试浏览器新开采集页面，并等它出现在调试目标里，好让来源能当场读到会话。
    /// </summary>
    /// <param name="client">已连接的 CDP 客户端。</param>
    /// <param name="kind">要采集的来源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>页面在等待窗口内出现时为 <see langword="true"/>。</returns>
    private async Task<bool> OpenUsagePageAndWaitAsync(
        IChromiumCdpClient client,
        AiQuotaProviderKind kind,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!await client.OpenPageAsync(UsagePageUrlOf(kind), cancellationToken).ConfigureAwait(false))
            {
                return false;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure(kind, "打开采集页面失败", ex);
            return false;
        }

        // 新标签页从创建到出现在调试目标里要一点时间，登录也可能花上一会儿：按短间隔轮询，最多等 20 秒。
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(20);

        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                await Task.Delay(800, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            if (await HasUsagePageAsync(client, kind, cancellationToken).ConfigureAwait(false))
            {
                // 页面出现后再给登录态与首屏脚本一点时间，避免正好读到空白页。
                try
                {
                    await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // 超时或关闭弹窗：仍然按已打开处理，交给来源自己判断。
                }

                return true;
            }
        }

        return false;
    }

    /// <summary>探测浏览器里是否已经打开该来源的采集页面；只读目标列表，不碰页面。</summary>
    /// <param name="client">已连接的 CDP 客户端。</param>
    /// <param name="kind">要采集的来源。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>找到匹配的页面目标时为 <see langword="true"/>；取值失败按没有页面处理。</returns>
    private async Task<bool> HasUsagePageAsync(
        IChromiumCdpClient client,
        AiQuotaProviderKind kind,
        CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<ChromiumTargetInfo> targets = await client
                .GetTargetsAsync(cancellationToken)
                .ConfigureAwait(false);

            return CdpPageFinder.FindPage(targets, uri => MatchesUsagePage(kind, uri)) is not null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogFailure(kind, "读取调试目标失败", ex);
            return false;
        }
    }

    /// <summary>该来源是否有可打开的采集页面；OpenCode Go 只走 API Key，没有页面。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <returns>使用网页采集的来源返回 <see langword="true"/>。</returns>
    private static bool SupportsUsagePage(AiQuotaProviderKind kind) => kind
        is AiQuotaProviderKind.GeminiWeb
        or AiQuotaProviderKind.AntigravityWeb
        or AiQuotaProviderKind.WorkBuddy
        or AiQuotaProviderKind.DeepSeekWeb;

    /// <summary>判断一个地址是不是该来源的采集页面，复用各来源自己的匹配规则。</summary>
    /// <param name="kind">AI 额度来源。</param>
    /// <param name="uri">调试目标的地址。</param>
    /// <returns>是采集页面时为 <see langword="true"/>。</returns>
    private static bool MatchesUsagePage(AiQuotaProviderKind kind, Uri uri) => kind switch
    {
        AiQuotaProviderKind.GeminiWeb => GeminiWebQuotaProvider.IsUsagePage(uri),
        AiQuotaProviderKind.AntigravityWeb => AntigravityWebQuotaProvider.IsRemotePage(uri),
        AiQuotaProviderKind.WorkBuddy => WorkBuddyQuotaProvider.IsUsagePage(uri),
        AiQuotaProviderKind.DeepSeekWeb => DeepSeekWebQuotaProvider.IsUsagePage(uri),
        _ => false,
    };

    private static AiQuotaSnapshot Failure(IAiQuotaProvider provider, DateTimeOffset now, string reason) => new()
    {
        Provider = provider.Kind,
        DisplayName = provider.DisplayName,
        FetchedAt = now,
        Succeeded = false,
        ErrorMessage = reason,
    };

    /// <summary>尽力释放客户端，失败不影响弹窗流程。</summary>
    private static async Task DisposeClientQuietlyAsync(IChromiumCdpClient client)
    {
        try
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 连接已经断开时释放可能抛异常，忽略。
        }
    }
}
