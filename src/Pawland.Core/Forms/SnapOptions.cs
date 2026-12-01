namespace Pawland.Core.Forms;

/// <summary>
/// 吸附判定参数：允许的边缘集合与吸附阈值。
/// </summary>
/// <param name="AllowedEdges">允许参与判定的边缘。</param>
/// <param name="ThresholdPixels">吸附阈值，物理像素。</param>
public readonly record struct SnapOptions(SnapEdges AllowedEdges, double ThresholdPixels)
{
    /// <summary>默认吸附阈值，24 逻辑像素（ADR-0002）。</summary>
    public const double DefaultThresholdDip = 24.0;

    /// <summary>
    /// 按 1 倍 DPI 换算出的默认参数：全部边缘、阈值 24 物理像素。
    /// 真机应改用 <see cref="FromDip"/>，由调用方传入当前 DPI 缩放。
    /// </summary>
    public static SnapOptions Default => new(SnapEdges.All, DefaultThresholdDip);

    /// <summary>
    /// 把 24 逻辑像素的阈值按 DPI 缩放换算成物理像素（ADR-0002：坐标与阈值统一用物理像素，
    /// 换算集中在平台层，Core 只消费换算后的结果）。
    /// </summary>
    /// <param name="allowedEdges">允许参与判定的边缘。</param>
    /// <param name="dpiScale">DPI 缩放，1.0 表示 96 DPI，必须为正数。</param>
    /// <returns>换算后的参数。</returns>
    public static SnapOptions FromDip(SnapEdges allowedEdges, double dpiScale)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpiScale);

        return new SnapOptions(allowedEdges, DefaultThresholdDip * dpiScale);
    }

    /// <summary>判断某条边缘是否在允许集合内。</summary>
    /// <param name="edge">待判断的边缘，必须是单个标志位。</param>
    /// <returns>是否允许吸附到该边缘。</returns>
    public bool Allows(SnapEdges edge) => edge != SnapEdges.None && (AllowedEdges & edge) == edge;
}
