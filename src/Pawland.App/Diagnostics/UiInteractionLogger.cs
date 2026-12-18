using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Pawland.App.SettingsUi;
using Pawland.Core.Diagnostics;

namespace Pawland.App.Diagnostics;

/// <summary>
/// 全局 UI 点击与交互调试日志记录器
/// </summary>
internal static class UiInteractionLogger
{
    private const string ClickScope = "ui/click";
    private const string InputScope = "ui/input";
    private const int MaxControlLabelLength = 64;
    private const int MaxDetailLength = 160;

    private static Log? _log;
    private static int _handlersRegistered;

    /// <summary>
    /// 挂载日志实例并注册窗口级点击监听
    /// </summary>
    public static void Attach(Log log)
    {
        ArgumentNullException.ThrowIfNull(log);

        Volatile.Write(ref _log, log);

        if (Interlocked.Exchange(ref _handlersRegistered, 1) == 0)
        {
            EventManager.RegisterClassHandler(
                typeof(Window),
                ButtonBase.ClickEvent,
                new RoutedEventHandler(OnButtonClick),
                handledEventsToo: true);
            EventManager.RegisterClassHandler(
                typeof(Window),
                Hyperlink.ClickEvent,
                new RoutedEventHandler(OnHyperlinkClick),
                handledEventsToo: true);
        }
    }

    /// <summary>
    /// 记录非按钮控件的点击调试日志
    /// </summary>
    public static void LogClick(string source, string action, string? detail = null)
        => Write(ClickScope, source, "action", action, detail);

    /// <summary>
    /// 记录选择与提交类交互的调试日志
    /// </summary>
    public static void LogInput(string source, string control, string? detail = null)
        => Write(InputScope, source, "control", control, detail);

    private static void Write(string scope, string source, string verbKey, string verbValue, string? detail)
    {
        Log? log = Volatile.Read(ref _log);
        if (log is null || !log.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        string safeSource = LogRedactor.RedactSensitiveText(source, MaxControlLabelLength);
        string safeVerb = LogRedactor.RedactSensitiveText(verbValue, MaxControlLabelLength);

        var builder = new StringBuilder(96);
        builder.Append(safeSource.Length > 0 ? safeSource : "unknown");
        builder.Append(' ');
        builder.Append(verbKey);
        builder.Append('=');
        builder.Append(safeVerb.Length > 0 ? safeVerb : "unknown");

        if (!string.IsNullOrWhiteSpace(detail))
        {
            string safeDetail = LogRedactor.RedactSensitiveText(detail, MaxDetailLength);
            if (safeDetail.Length > 0)
            {
                builder.Append(' ');
                builder.Append(safeDetail);
            }
        }

        log.Write(DateTimeOffset.Now, LogLevel.Debug, scope, builder.ToString());
    }

    private static void OnButtonClick(object sender, RoutedEventArgs e)
    {
        Log? log = Volatile.Read(ref _log);
        if (log is null || !log.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        if (e.OriginalSource is not ButtonBase button)
        {
            return;
        }

        if (button.TemplatedParent is ScrollBar or Track or ComboBox or Slider)
        {
            return;
        }

        VisualContext context = ResolveContext(button, sender as Window);
        string controlLabel = ResolveButtonLabel(button);

        var builder = new StringBuilder(128);
        AppendLocation(builder, context);
        builder.Append(' ');
        builder.Append(button.GetType().Name);

        if (controlLabel.Length > 0)
        {
            builder.Append(" name=");
            builder.Append(controlLabel);
        }

        if (!string.IsNullOrWhiteSpace(context.CardContext))
        {
            builder.Append(' ');
            builder.Append(context.CardContext);
        }

        if (button is ToggleButton toggle)
        {
            builder.Append(" checked=");
            builder.Append(toggle.IsChecked switch
            {
                true => "true",
                false => "false",
                null => "null",
            });
        }

        log.Write(DateTimeOffset.Now, LogLevel.Debug, ClickScope, builder.ToString());
    }

    private static void OnHyperlinkClick(object sender, RoutedEventArgs e)
    {
        Log? log = Volatile.Read(ref _log);
        if (log is null || !log.IsEnabled(LogLevel.Debug))
        {
            return;
        }

        if (e.OriginalSource is not Hyperlink link)
        {
            return;
        }

        VisualContext context = ResolveContext(link, sender as Window);
        string target = LogRedactor.FormatHttpTarget(link.NavigateUri);
        string label = ResolveHyperlinkLabel(link);

        var builder = new StringBuilder(128);
        AppendLocation(builder, context);
        builder.Append(" Hyperlink");

        if (label.Length > 0)
        {
            builder.Append(" label=");
            builder.Append(label);
        }

        builder.Append(" target=");
        builder.Append(target.Length > 0 ? target : "(none)");

        log.Write(DateTimeOffset.Now, LogLevel.Debug, ClickScope, builder.ToString());
    }

    private static void AppendLocation(StringBuilder builder, VisualContext context)
    {
        builder.Append(context.WindowName);

        if (!string.IsNullOrEmpty(context.UserControlName))
        {
            builder.Append('/');
            builder.Append(context.UserControlName);
        }
    }

    private static VisualContext ResolveContext(DependencyObject start, Window? fallbackWindow)
    {
        string? windowName = null;
        string? userControlName = null;
        string? cardContext = null;

        DependencyObject? current = start;
        while (current is not null)
        {
            if (cardContext is null)
            {
                if (current is ProviderCard providerCard)
                {
                    cardContext = providerCard.DiagnosticContext;
                }
                else if (current is GoogleAccountCard googleCard)
                {
                    cardContext = googleCard.DiagnosticContext;
                }
            }

            if (userControlName is null && current is UserControl userControl)
            {
                userControlName = userControl.GetType().Name;
            }

            if (windowName is null && current is Window window)
            {
                windowName = window.GetType().Name;
            }

            current = GetParent(current);
        }

        windowName ??= fallbackWindow?.GetType().Name ?? "Window";
        return new VisualContext(windowName, userControlName, cardContext);
    }

    private static DependencyObject? GetParent(DependencyObject node)
    {
        if (node is Visual or Visual3D)
        {
            DependencyObject? visualParent = VisualTreeHelper.GetParent(node);
            if (visualParent is not null)
            {
                return visualParent;
            }
        }

        return LogicalTreeHelper.GetParent(node);
    }

    private static string ResolveButtonLabel(ButtonBase button)
    {
        if (!string.IsNullOrWhiteSpace(button.Name))
        {
            return LogRedactor.RedactSensitiveText(button.Name, MaxControlLabelLength);
        }

        string automationName = AutomationProperties.GetName(button);
        if (!string.IsNullOrWhiteSpace(automationName))
        {
            return LogRedactor.RedactSensitiveText(automationName, MaxControlLabelLength);
        }

        if (button.ToolTip is string toolTip && !string.IsNullOrWhiteSpace(toolTip))
        {
            return LogRedactor.RedactSensitiveText(toolTip, MaxControlLabelLength);
        }

        if (button.Content is string contentText && !string.IsNullOrWhiteSpace(contentText))
        {
            return LogRedactor.RedactSensitiveText(contentText, MaxControlLabelLength);
        }

        return string.Empty;
    }

    private static string ResolveHyperlinkLabel(Hyperlink link)
    {
        if (!string.IsNullOrWhiteSpace(link.Name))
        {
            return LogRedactor.RedactSensitiveText(link.Name, MaxControlLabelLength);
        }

        string automationName = AutomationProperties.GetName(link);
        if (!string.IsNullOrWhiteSpace(automationName))
        {
            return LogRedactor.RedactSensitiveText(automationName, MaxControlLabelLength);
        }

        foreach (Inline inline in link.Inlines)
        {
            if (inline is Run run && !string.IsNullOrWhiteSpace(run.Text))
            {
                return LogRedactor.RedactSensitiveText(run.Text, MaxControlLabelLength);
            }
        }

        return string.Empty;
    }

    private readonly record struct VisualContext(
        string WindowName,
        string? UserControlName,
        string? CardContext);
}
