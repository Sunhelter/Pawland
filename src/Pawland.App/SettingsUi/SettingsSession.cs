using System.Diagnostics;
using System.IO;
using Pawland.App.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口的会话上下文（ADR-0006、ADR-0007）：把宿主已装配好的配置、存储、胶囊组合根与调度器
/// 交给 5 个分组页共用，并统一处理「改完即存盘并让灵动岛生效」以及窗口关闭时的取消与解绑。
/// </summary>
/// <remarks>
/// <para>本类不新建 <c>HttpClient</c> 或 <c>DpapiSecretStore</c>：
/// 这些都由 <see cref="CapsuleComposition"/> 持有一份，设置页只读复用，避免重复建连。</para>
/// <para>关闭窗口时 <see cref="Dispose"/> 会取消 <see cref="Token"/> 并解绑调度器事件，
/// 在途的城市搜索与单源刷新因此不会在窗口销毁后回到界面。</para>
/// </remarks>
internal sealed class SettingsSession : IDisposable
{
    private readonly Action? _onSettingsApplied;
    private readonly Func<bool>? _readPetVisible;
    private readonly Action<bool>? _writePetVisible;
    private readonly CancellationTokenSource _lifetime = new();

    private bool _petVisible;
    private bool _disposed;

    /// <param name="settings">已加载的配置对象，页面直接改它。</param>
    /// <param name="store">配置存储；为 <see langword="null"/> 时改动只在本会话生效。</param>
    /// <param name="settingsFilePath">配置文件路径，用于展示与打开目录。</param>
    /// <param name="composition">胶囊组合根，提供凭据、地理编码与桥接状态机。</param>
    /// <param name="coordinator">胶囊调度器，提供刷新入口与实时更新事件。</param>
    /// <param name="onSettingsApplied">保存后通知宿主重新应用配置的回调。</param>
    /// <param name="readPetVisible">读取小猫当前可见性；为 <see langword="null"/> 时退回配置值。</param>
    /// <param name="writePetVisible">切换小猫可见性。</param>
    public SettingsSession(
        PawlandSettings settings,
        ISettingsStore? store = null,
        string? settingsFilePath = null,
        CapsuleComposition? composition = null,
        CapsuleCoordinator? coordinator = null,
        Action? onSettingsApplied = null,
        Func<bool>? readPetVisible = null,
        Action<bool>? writePetVisible = null)
    {
        ArgumentNullException.ThrowIfNull(settings);

        Settings = settings;
        Store = store;
        SettingsFilePath = settingsFilePath;
        Composition = composition;
        Coordinator = coordinator;
        _onSettingsApplied = onSettingsApplied;
        _readPetVisible = readPetVisible;
        _writePetVisible = writePetVisible;
        _petVisible = readPetVisible?.Invoke() ?? settings.Pet.Visible;

        if (coordinator is not null)
        {
            coordinator.Updated += OnCoordinatorUpdated;
            coordinator.RefreshStateChanged += OnCoordinatorRefreshStateChanged;
        }
    }

    /// <summary>任一胶囊数据或刷新状态变化，页面据此重绘。</summary>
    public event EventHandler? Updated;

    /// <summary>刷新开始或结束，页面据此启用/禁用按钮。</summary>
    public event EventHandler? RefreshStateChanged;

    /// <summary>小猫可见性变化（本窗口切换或托盘切换都会触发）。</summary>
    public event EventHandler? PetVisibilityChanged;

    public PawlandSettings Settings { get; }

    /// <summary>配置存储；为 <see langword="null"/> 时表示本次会话不持久化。</summary>
    public ISettingsStore? Store { get; }

    /// <summary>配置文件路径，没有启用存储时为 <see langword="null"/>。</summary>
    public string? SettingsFilePath { get; }

    /// <summary>胶囊组合根；宿主未提供时为 <see langword="null"/>，页面据此降级为只读展示。</summary>
    public CapsuleComposition? Composition { get; }

    /// <summary>胶囊调度器；宿主未提供时为 <see langword="null"/>。</summary>
    public CapsuleCoordinator? Coordinator { get; }

    /// <summary>当前城市的唯一真源；调度器未提供时为 <see langword="null"/>。</summary>
    /// <remarks><see cref="ICurrentPlaceService.Changed"/> 在后台线程触发，订阅方需自行切回 UI 线程。</remarks>
    public ICurrentPlaceService? CurrentPlace => Coordinator?.CurrentPlace;

    /// <summary>共享的自动定位服务；调度器未提供时为 <see langword="null"/>。</summary>
    /// <remarks><see cref="IAutoLocationService.StateChanged"/> 在后台线程触发，订阅方需自行切回 UI 线程。</remarks>
    public IAutoLocationService? AutoLocation => Coordinator?.AutoLocation;

    /// <summary>窗口级取消令牌，关闭窗口时取消。</summary>
    public CancellationToken Token => _lifetime.Token;

    /// <summary>窗口是否已关闭；晚到的异步结果据此直接丢弃。</summary>
    public bool IsClosed => _disposed;

    public bool IsPetVisible => _readPetVisible?.Invoke() ?? _petVisible;

    public void SetPetVisible(bool visible)
    {
        if (_disposed)
        {
            return;
        }

        _writePetVisible?.Invoke(visible);
        _petVisible = IsPetVisible;
        PetVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>由宿主在托盘切换可见性后同步，不重复触发写入。</summary>
    public void NotifyPetVisibility(bool visible)
    {
        if (_disposed)
        {
            return;
        }

        _petVisible = visible;
        PetVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// 保存配置并让灵动岛生效。改动即时写盘：设置页所有控件都在改动后调用本方法。
    /// </summary>
    /// <returns>失败原因；保存成功或本次会话不持久化时为 <see langword="null"/>。</returns>
    public string? SaveAndApply()
    {
        if (_disposed)
        {
            return null;
        }

        string? error = null;

        if (Store is not null)
        {
            try
            {
                Store.Save(Settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = $"保存配置失败：{ex.Message}";
            }
        }

        // 即使写盘失败也继续应用：本次会话内的体验不该被磁盘权限问题挡住。
        _onSettingsApplied?.Invoke();
        return error;
    }

    /// <summary>用默认浏览器打开一个链接。</summary>
    /// <returns>已交给默认浏览器时为 <see langword="true"/>；环境不支持或启动失败时为 <see langword="false"/>。</returns>
    public static bool TryOpenUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException
            or NotSupportedException or IOException)
        {
            return false;
        }
    }

    /// <summary>用文件资源管理器打开一个目录，失败时返回中文原因。</summary>
    /// <returns>打开成功时为 <see langword="null"/>。</returns>
    /// <remarks>
    /// 交给 shell 打开目录时 <see cref="Process.Start(ProcessStartInfo)"/> 可能返回 <see langword="null"/>
    /// （由资源管理器进程接管），这不代表失败，因此只按是否抛异常判定结果。
    /// </remarks>
    public static string? TryOpenDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "目录路径为空。";
        }

        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return $"打开文件资源管理器失败：{ex.Message}";
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (Coordinator is not null)
        {
            Coordinator.Updated -= OnCoordinatorUpdated;
            Coordinator.RefreshStateChanged -= OnCoordinatorRefreshStateChanged;
        }

        Updated = null;
        RefreshStateChanged = null;
        PetVisibilityChanged = null;

        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void OnCoordinatorUpdated(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            Updated?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnCoordinatorRefreshStateChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
        {
            RefreshStateChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
