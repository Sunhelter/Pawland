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
    /// 上次退出时的形态（仅允许自由态或岛态，拖拽与吸附等中间态不落盘）。
    /// 序列化为字符串（见 <see cref="SettingsJsonContext"/>），便于人工查阅配置文件。
    /// </summary>
    public PetForm Form { get; set; } = PetForm.Free;

    /// <summary>上次窗口左上角的水平坐标（物理像素）；无记录时为 <see langword="null"/>。</summary>
    public double? X { get; set; }

    /// <summary>上次窗口左上角的垂直坐标（物理像素）；无记录时为 <see langword="null"/>。</summary>
    public double? Y { get; set; }

    /// <summary>修正反序列化后的异常状态：非稳定形态回落为 <see cref="PetForm.Free"/>，非有限坐标置空。</summary>
    internal void Normalize()
    {
        if (Form is not (PetForm.Free or PetForm.Islanded))
        {
            Form = PetForm.Free;
        }

        if (X is double x && !double.IsFinite(x))
        {
            X = null;
        }

        if (Y is double y && !double.IsFinite(y))
        {
            Y = null;
        }
    }
}
