namespace Pawland.Pet;

/// <summary>
/// 小猫视图工厂
/// </summary>
public static class PetViewFactory
{
    /// <summary>
    /// 创建占位小猫视图
    /// </summary>
    public static IPetViewHost CreatePlaceholder() => new PlaceholderCatView();
}
