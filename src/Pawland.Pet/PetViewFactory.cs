namespace Pawland.Pet;

/// <summary>
/// 小猫视图工厂：宿主仅通过此工厂获取视图，不直接实例化具体实现，替换视图时无需修改宿主代码（ADR-0003）。
/// </summary>
public static class PetViewFactory
{
    /// <summary>创建占位小猫视图；切换正式矢量视图时仅需替换本方法内部实现。</summary>
    /// <returns>可放入宿主窗口的视图对象。</returns>
    public static IPetViewHost CreatePlaceholder() => new PlaceholderCatView();
}
