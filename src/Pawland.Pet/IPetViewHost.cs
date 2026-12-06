using System.Windows;
using Pawland.Core.Views;

namespace Pawland.Pet;

/// <summary>
/// 小猫视图宿主契约：在 <see cref="IPetView"/> 之上提供可视元素，供宿主窗口挂载。
/// </summary>
/// <remarks>
/// 契约本身留在 <c>Pawland.Core</c>（不依赖 WPF），<see cref="Visual"/> 属于视图层的实现细节，
/// 因此定义于本程序集。宿主仅持有本接口与工厂，不引用 <c>Path</c> / <c>Ellipse</c> 等绘制类型（ADR-0003）。
/// </remarks>
public interface IPetViewHost : IPetView
{
    /// <summary>可直接挂载至宿主窗口可视树的小猫视图元素。</summary>
    FrameworkElement Visual { get; }
}
