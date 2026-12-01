namespace Pawland.Pet;

/// <summary>
/// 小猫视图工厂：App 只通过这里拿视图，不 new 具体实现，替换视图时不改宿主代码（ADR-0003）。
/// </summary>
public static class PetViewFactory
{
    /// <summary>创建占位小猫视图。Phase 3 换正式矢量视图时仅替换本方法的实现。</summary>
    /// <returns>可放入窗口的视图宿主。</returns>
    public static IPetViewHost CreatePlaceholder() => new PlaceholderCatView();
}
