using System.Diagnostics;
using System.IO;
using Pawland.App.Capsules;
using Pawland.Core.Location;
using Pawland.Core.Security;
using Pawland.Core.Settings;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 设置窗口导航页契约
/// </summary>
internal interface ISettingsPage
{
    void Refresh();

    void Detach();
}

/// <summary>
/// 设置窗口共享会话
/// </summary>
internal sealed class SettingsSession : IDisposable
{
    private readonly Action? _onSettingsApplied;
    private readonly Func<bool>? _readPetVisible;
    private readonly Action<bool>? _writePetVisible;
    private readonly CancellationTokenSource _lifetime = new();

    private bool _petVisible;
    private bool _disposed;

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

    public event EventHandler? Updated;

    public event EventHandler? RefreshStateChanged;

    public event EventHandler? PetVisibilityChanged;

    public PawlandSettings Settings { get; }

    public ISettingsStore? Store { get; }

    public string? SettingsFilePath { get; }

    public CapsuleComposition? Composition { get; }

    public CapsuleCoordinator? Coordinator { get; }

    // 后台线程触发 Changed 事件，订阅方需切回界面线程处理。
    public ICurrentPlaceService? CurrentPlace => Coordinator?.CurrentPlace;

    public IAutoLocationService? AutoLocation => Coordinator?.AutoLocation;

    public CancellationToken Token => _lifetime.Token;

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

    /// <summary>
    /// 同步外部切换的小猫显隐状态
    /// </summary>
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
    /// 检查安全存储槽位是否已写入非空凭据
    /// </summary>
    public bool HasSavedSecret(string slot)
    {
        if (Composition is not { } composition)
        {
            return false;
        }

        try
        {
            return !string.IsNullOrWhiteSpace(composition.Secrets.ReadString(slot));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// 保存配置并通知宿主应用
    /// </summary>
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

        // 即使写盘失败也继续应用，避免磁盘权限问题阻断当前会话。
        _onSettingsApplied?.Invoke();
        return error;
    }

    /// <summary>
    /// 用默认浏览器打开指定链接
    /// </summary>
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

    /// <summary>
    /// 用文件资源管理器打开指定目录
    /// </summary>
    public static string? TryOpenDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "目录路径为空。";
        }

        try
        {
            Directory.CreateDirectory(path);

            // Shell 接管目录打开时 Process.Start 可能返回 null，不表示失败。
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException)
        {
            return $"打开文件资源管理器失败：{ex.Message}";
        }
    }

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
