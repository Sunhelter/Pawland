using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 轻量数字输入框：原生 Fluent 输入框外观 + 右侧上下步进按钮（ADR-0006）。
/// </summary>
/// <remarks>
/// <para>WPF 没有 <c>NumberBox</c> 控件，WinUI 那套又不能直接用（不引第三方 UI 库），
/// 因此这里只拼原生资源：外框给填充与描边，内层 <see cref="TextBox"/> 保持透明底、无描边，
/// 右侧两个步进按钮各推进 1。</para>
/// <para>控件不做校验与落盘：失焦、回车、点步进按钮后统一抛 <see cref="Committed"/>，
/// 由宿主按业务区间回填并保存，避免两套校验口径。</para>
/// </remarks>
internal sealed partial class SettingsNumberBox : UserControl
{
    /// <summary>Fluent TextBox 模板里「清空」按钮的部件名（.NET 10 用 <c>DeleteButton</c>，.NET 9 用 <c>ClearButton</c>）。</summary>
    private static readonly string[] ClearButtonPartNames = ["DeleteButton", "ClearButton"];

    /// <summary>初始化轻量数字输入框并挂载清空按钮隐藏逻辑。</summary>
    public SettingsNumberBox()
    {
        InitializeComponent();
        InnerBox.Loaded += OnInnerBoxLoaded;
    }

    /// <summary>文本需要校验并落盘：失焦、回车或点击步进按钮时触发。</summary>
    public event EventHandler? Committed;

    /// <summary>步进与回填的下限，默认 1。</summary>
    public int Minimum { get; set; } = 1;

    /// <summary>步进的上限；宿主可收窄，避免步进越过业务允许的区间。</summary>
    public int Maximum { get; set; } = int.MaxValue;

    /// <summary>输入框文本；宿主回填有效值时直接赋值即可。</summary>
    public string Text
    {
        get => InnerBox.Text;
        set => InnerBox.Text = value;
    }

    private void OnInnerLostFocus(object sender, RoutedEventArgs e) => Committed?.Invoke(this, EventArgs.Empty);

    private void OnInnerBoxLoaded(object sender, RoutedEventArgs e)
    {
        InnerBox.Loaded -= OnInnerBoxLoaded;
        HideClearButton();
    }

    /// <summary>
    /// 隐藏 Fluent TextBox 自带的「清空」按钮：点击该按钮后会立即被宿主回填为当前有效值，
    /// 造成无效交互错觉。数字框不需要清空入口，直接按模板部件名隐藏。
    /// </summary>
    private void HideClearButton()
    {
        foreach (string partName in ClearButtonPartNames)
        {
            if (InnerBox.Template?.FindName(partName, InnerBox) is UIElement part)
            {
                part.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void OnInnerKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                Committed?.Invoke(this, EventArgs.Empty);
                e.Handled = true;
                break;

            case Key.Up:
                Step(1);
                e.Handled = true;
                break;

            case Key.Down:
                Step(-1);
                e.Handled = true;
                break;
        }
    }

    private void OnUpClick(object sender, RoutedEventArgs e) => Step(1);

    private void OnDownClick(object sender, RoutedEventArgs e) => Step(-1);

    /// <summary>按 1 步进并夹在 [<see cref="Minimum"/>, <see cref="Maximum"/>] 内，随后交给宿主落盘。</summary>
    private void Step(int delta)
    {
        int current = int.TryParse(InnerBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? value
            : Minimum;

        // 用 long 计算再钳位：当前值已在边界时加 1 不会溢出。
        int next = (int)Math.Clamp((long)current + delta, Minimum, Maximum);
        InnerBox.Text = next.ToString(CultureInfo.InvariantCulture);
        Committed?.Invoke(this, EventArgs.Empty);
    }
}
