using System.Windows;
using Pawland.Core.Views;

namespace Pawland.Pet;

/// <summary>
/// 小猫视图宿主契约：在 <see cref="IPetView"/> 之上补一个可视元素，供 <c>App</c> 放进窗口。
/// </summary>
/// <remarks>
/// 契约本身留在 <c>Pawland.Core</c>（不依赖 WPF），<see cref="Visual"/> 属于视图层的实现细节，
/// 因此放在本程序集。App 只持有本接口与工厂，不引用 <c>Path</c> / <c>Ellipse</c> 等绘制类型（ADR-0003）。
/// </remarks>
public interface IPetViewHost : IPetView
{
    /// <summary>可直接放进宿主窗口可视树的小猫画面。</summary>
    FrameworkElement Visual { get; }
}
