using System.Windows.Controls;

namespace Pawland.App.SettingsUi;

/// <summary>
/// 陪伴外观设置页
/// </summary>
internal sealed partial class PetPage : UserControl, ISettingsPage
{
    public PetPage() => InitializeComponent();

    public void Refresh()
    {
    }

    public void Detach()
    {
    }
}
