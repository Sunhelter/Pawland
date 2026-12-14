using System.Windows;
using System.Windows.Interop;
using Pawland.Core.Forms;
using Pawland.Native.Windowing;

namespace Pawland.App.Shell;

/// <summary>
/// 贴边吸附预览虚影窗口
/// </summary>
internal sealed partial class IslandGhostWindow : Window
{
    private double _lastWidth;
    private double _lastHeight;
    private IslandDockEdge _lastEdge = (IslandDockEdge)(-1);
    private PixelPoint _lastPosition;
    private uint _appliedDpi;
    private bool _hasTarget;
    private bool _syncingBounds;
    private HwndSource? _source;

    public IslandGhostWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    public double Scale { get; private set; } = 1.0;

    /// <summary>
    /// 预建窗口句柄
    /// </summary>
    public void EnsureHandleCreated()
    {
        if (Handle != IntPtr.Zero)
        {
            return;
        }

        _ = new WindowInteropHelper(this).EnsureHandle();
    }

    /// <summary>
    /// 在指定屏幕位置显示贴边刘海虚影
    /// </summary>
    public void ShowPreview(PixelPoint position, double widthDip, double heightDip, IslandDockEdge edge, uint targetDpi)
    {
        EnsureHandleCreated();
        IntPtr handle = Handle;

        bool dipSizeChanged = Math.Abs(Width - widthDip) >= 0.01 || Math.Abs(Height - heightDip) >= 0.01;
        if (Math.Abs(Width - widthDip) >= 0.01)
        {
            Width = widthDip;
        }

        if (Math.Abs(Height - heightDip) >= 0.01)
        {
            Height = heightDip;
        }

        if (Math.Abs(_lastWidth - widthDip) >= 0.01
            || Math.Abs(_lastHeight - heightDip) >= 0.01
            || _lastEdge != edge)
        {
            _lastWidth = widthDip;
            _lastHeight = heightDip;
            _lastEdge = edge;
            RebuildSurface();
        }

        _lastPosition = position;
        _hasTarget = true;

        uint normalizedDpi = DpiConversion.Normalize(targetDpi);
        PixelRect targetBounds = WindowMaterial.BuildPhysicalBounds(position, widthDip, heightDip, normalizedDpi);

        // 仅在首次显示、跨到不同 DPI 显示器或槽位尺寸变化时一次性同步物理边界，同屏拖拽移动帧只做纯位移。
        if (!IsVisible || _appliedDpi != normalizedDpi || dipSizeChanged)
        {
            SyncBounds(handle, targetBounds, normalizedDpi);
        }
        else
        {
            MoveTo(position);
        }

        if (!IsVisible)
        {
            Show();

            if (!WindowMaterial.MatchesPhysicalBounds(handle, targetBounds))
            {
                SyncBounds(handle, targetBounds, normalizedDpi);
            }
            else
            {
                MoveTo(position);
            }
        }
    }

    /// <summary>
    /// 隐藏吸附虚影
    /// </summary>
    public void HidePreview()
    {
        _hasTarget = false;
        if (IsVisible)
        {
            Hide();
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        UpdateScale();
        RebuildSurface();

        if (!_syncingBounds && IsVisible && _hasTarget)
        {
            uint currentDpi = MonitorQuery.DpiForWindow(Handle);
            SyncBounds(Handle, WindowMaterial.BuildPhysicalBounds(_lastPosition, Width, Height, currentDpi), currentDpi);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _source?.RemoveHook(WndProc);
        _source = null;
        base.OnClosed(e);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        WindowMaterial.MakeNonActivatingToolWindow(this);
        WindowHost.TryApplyClickThrough(Handle);
        UpdateScale();

        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            _source = source;
            source.AddHook(WndProc);
        }
    }

    private void UpdateScale()
    {
        if (Handle != IntPtr.Zero)
        {
            Scale = DpiConversion.Scale(MonitorQuery.DpiForWindow(Handle));
        }
    }

    private void RebuildSurface()
    {
        if (_lastWidth <= 0.0 || _lastHeight <= 0.0)
        {
            return;
        }

        FillPath.Data = NotchGeometry.CreateFill(_lastWidth, _lastHeight, _lastEdge);
        OutlinePath.Data = NotchGeometry.CreateOutline(_lastWidth, _lastHeight, _lastEdge);
    }

    private void SyncBounds(IntPtr handle, PixelRect bounds, uint targetDpi)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        _syncingBounds = true;
        try
        {
            if (WindowHost.TrySetBounds(handle, bounds))
            {
                _appliedDpi = targetDpi;
            }
        }
        finally
        {
            _syncingBounds = false;
        }
    }

    private void MoveTo(PixelPoint position)
    {
        if (Handle != IntPtr.Zero)
        {
            WindowHost.TryMoveTo(Handle, position);
        }
    }

    // 预览窗全程只作视觉提示，命中测试直接穿透。
    private static IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WindowMessage.HitTest)
        {
            handled = true;
            return new IntPtr((int)HitTestResult.Transparent);
        }

        return IntPtr.Zero;
    }
}
