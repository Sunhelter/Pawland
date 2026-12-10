using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 轻量数字输入框
/// </summary>
internal sealed partial class SettingsNumberBox : UserControl
{
    // 隐藏 Fluent TextBox 自带清空按钮，避免点击后被宿主回填造成无效交互。
    private static readonly string[] ClearButtonPartNames = ["DeleteButton", "ClearButton"];

    public SettingsNumberBox()
    {
        InitializeComponent();
        InnerBox.Loaded += OnInnerBoxLoaded;
    }

    public event EventHandler? Committed;

    public int Minimum { get; set; } = 1;

    public int Maximum { get; set; } = int.MaxValue;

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

    private void Step(int delta)
    {
        int current = int.TryParse(InnerBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            ? value
            : Minimum;

        // 先转 long 再钳位，防止处于 int.MaxValue 边界时步进溢出。
        int next = (int)Math.Clamp((long)current + delta, Minimum, Maximum);
        InnerBox.Text = next.ToString(CultureInfo.InvariantCulture);
        Committed?.Invoke(this, EventArgs.Empty);
    }
}
