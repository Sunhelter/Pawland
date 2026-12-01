using Pawland.Core.Forms;

namespace Pawland.Core.Settings;

/// <summary>
/// 小猫本体的持久化状态：可见性、形态与上次位置（ADR-0002 要求位置与显示器归属可恢复）。
/// </summary>
/// <remarks>
/// 位置以物理像素记录，与 <see cref="PetFormMachine.Position"/> 同一坐标系；
/// 首次启动或配置里没有位置时两个坐标为 <see langword="null"/>，由宿主回落到主屏工作区右下角。
/// 显示器断开或分辨率变化后位置可能落在工作区之外，恢复时由调用方用
/// <see cref="WorkAreaGeometry.FitsWithin"/> 校验。
/// </remarks>
public sealed class PetSettings
{
    /// <summary>小猫是否在桌面上显示。</summary>
    public bool Visible { get; set; } = true;

    /// <summary>
    /// 上次退出时的形态。只可能是自由态或岛态，拖拽与吸附这类中间态不落盘。
    /// 序列化为字符串（见 <see cref="SettingsJsonContext"/>），手改配置时不必记枚举序号。
    /// </summary>
    public PetForm Form { get; set; } = PetForm.Free;

    /// <summary>上次窗口左上角的水平坐标（物理像素）；没有记忆时为 <see langword="null"/>。</summary>
    public double? X { get; set; }

    /// <summary>上次窗口左上角的垂直坐标（物理像素）；没有记忆时为 <see langword="null"/>。</summary>
    public double? Y { get; set; }
}
