namespace Pawland.Core.Settings;

/// <summary>小猫本体状态：用户从托盘隐藏后，下次启动保持隐藏。</summary>
public sealed class PetSettings
{
    /// <summary>小猫是否在桌面上显示。</summary>
    public bool Visible { get; set; } = true;
}
