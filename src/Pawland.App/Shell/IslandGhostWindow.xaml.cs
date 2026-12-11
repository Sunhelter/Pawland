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
    private HwndSource? _source;

    public IslandGhostWindow()
    {
        InitializeComponent();
        SourceInitialized += OnSourceInitialized;
    }

    /// <summary>
    /// 预建窗口句柄
    /// </summary>
    public void EnsureHandleCreated()
    {
        if (new WindowInteropHelper(this).Handle != IntPtr.Zero)
        {
            return;
        }

        _ = new WindowInteropHelper(this).EnsureHandle();
    }

    /// <summary>
    /// 在指定屏幕位置显示贴边刘海虚影
    /// </summary>
    public void ShowPreview(PixelPoint position, double widthDip, double heightDip, IslandDockEdge edge)
    {
        EnsureHandleCreated();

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

            FillPath.Data = NotchGeometry.CreateFill(widthDip, heightDip, edge);
            OutlinePath.Data = NotchGeometry.CreateOutline(widthDip, heightDip, edge);
        }

        MoveTo(position);

        if (!IsVisible)
        {
            Show();
            MoveTo(position);
        }
    }

    /// <summary>
    /// 隐藏吸附虚影
    /// </summary>
    public void HidePreview()
    {
        if (IsVisible)
        {
            Hide();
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
        WindowHost.TryApplyClickThrough(new WindowInteropHelper(this).Handle);

        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            _source = source;
            source.AddHook(WndProc);
        }
    }

    private void MoveTo(PixelPoint position)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            WindowHost.TryMoveTo(handle, position);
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
