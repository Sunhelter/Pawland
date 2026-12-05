namespace Pawland.Core.Forms;

/// <summary>
/// 吸附判定参数：允许的边缘集合与吸附阈值。
/// </summary>
public readonly record struct SnapOptions
{
    /// <summary>默认吸附阈值，24 逻辑像素（ADR-0002）。</summary>
    public const double DefaultThresholdDip = 24.0;

    /// <summary>初始化吸附判定参数。</summary>
    /// <param name="allowedEdges">允许参与判定的边缘。</param>
    /// <param name="thresholdPixels">吸附阈值，物理像素，必须为有限且非负的数。</param>
    public SnapOptions(SnapEdges allowedEdges, double thresholdPixels)
    {
        // NaN 会使所有距离比较恒为 false、判定静默失效，因此在此处拦截。
        NumericGuard.NonNegative(thresholdPixels, nameof(thresholdPixels));

        AllowedEdges = allowedEdges;
        ThresholdPixels = thresholdPixels;
    }

    /// <summary>允许参与判定的边缘。</summary>
    public SnapEdges AllowedEdges { get; }

    /// <summary>吸附阈值，物理像素。</summary>
    public double ThresholdPixels { get; }

    /// <summary>
    /// 按 1 倍 DPI 换算出的默认参数：顶边与左右边框、阈值 24 物理像素。
    /// 底边成岛需显式传入 <see cref="SnapEdges.Bottom"/>，真机应改用 <see cref="FromDip"/>。
    /// </summary>
    public static SnapOptions Default => new(SnapEdges.All, DefaultThresholdDip);

    /// <summary>
    /// 把 24 逻辑像素的阈值按 DPI 缩放换算成物理像素（ADR-0002：坐标与阈值统一用物理像素，
    /// 换算集中在平台层，Core 只消费换算后的结果）。
    /// </summary>
    /// <param name="allowedEdges">允许参与判定的边缘。</param>
    /// <param name="dpiScale">DPI 缩放，1.0 表示 96 DPI，必须为大于 0 的有限数。</param>
    public static SnapOptions FromDip(SnapEdges allowedEdges, double dpiScale)
    {
        NumericGuard.Positive(dpiScale, nameof(dpiScale));

        return new SnapOptions(allowedEdges, DefaultThresholdDip * dpiScale);
    }

    /// <summary>判断某条边缘是否在允许集合内。</summary>
    /// <param name="edge">待判断的边缘，必须是单个标志位。</param>
    /// <returns>是否允许吸附到该边缘。</returns>
    public bool Allows(SnapEdges edge) => edge != SnapEdges.None && (AllowedEdges & edge) == edge;
}
