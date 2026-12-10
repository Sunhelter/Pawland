using System.Windows;
using Pawland.Core.Views;

namespace Pawland.Pet;

/// <summary>
/// 小猫视图宿主契约
/// </summary>
public interface IPetViewHost : IPetView
{
    FrameworkElement Visual { get; }
}
