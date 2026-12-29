using System.Windows;
using System.Windows.Input;

namespace Pawland.App.Shell;

/// <summary>
/// 全应用键盘焦点外框统一抑制器
/// </summary>
internal static class FocusVisualSuppressor
{
    private static int _registered;

    /// <summary>
    /// 注册窗口级监听并清除控件默认键盘焦点外框
    /// </summary>
    public static void Attach()
    {
        if (Interlocked.Exchange(ref _registered, 1) != 0)
        {
            return;
        }

        EventManager.RegisterClassHandler(
            typeof(Window),
            Keyboard.PreviewGotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(OnKeyboardFocusChanging),
            handledEventsToo: true);
        EventManager.RegisterClassHandler(
            typeof(Window),
            Keyboard.GotKeyboardFocusEvent,
            new KeyboardFocusChangedEventHandler(OnKeyboardFocusChanging),
            handledEventsToo: true);
        EventManager.RegisterClassHandler(
            typeof(Window),
            Keyboard.PreviewKeyDownEvent,
            new KeyEventHandler(OnPreviewKeyDown),
            handledEventsToo: true);
    }

    private static void OnKeyboardFocusChanging(object sender, KeyboardFocusChangedEventArgs e)
    {
        ClearFocusVisual(e.NewFocus);
        ClearFocusVisual(e.OriginalSource);
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.System or Key.LeftAlt or Key.RightAlt or Key.Tab)
        {
            ClearFocusVisual(Keyboard.FocusedElement);
            ClearFocusVisual(e.OriginalSource);
        }
    }

    private static void ClearFocusVisual(object? target)
    {
        // 直接置空实例级 FocusVisualStyle，避免覆写 Fluent 2 隐式样式并保留输入框内置聚焦指示线。
        if (target is FrameworkElement element && element.FocusVisualStyle is not null)
        {
            element.FocusVisualStyle = null;
            return;
        }

        if (target is FrameworkContentElement contentElement && contentElement.FocusVisualStyle is not null)
        {
            contentElement.FocusVisualStyle = null;
        }
    }
}
