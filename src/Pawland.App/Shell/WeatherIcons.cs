using System.Windows;
using System.Windows.Media;
using Pawland.Core.Capsules;

namespace Pawland.App.Shell;

/// <summary>
/// 收起态胶囊与展开卡片使用的天气矢量图标（ADR-0006）。
/// </summary>
/// <remarks>
/// <para>不用 <c>☀</c> / <c>⛅</c> 这类文字符号：符号在不同字号与字体下笔画粗细差得很多，
/// 13px 时会被系统渲染成一圈细碎的花瓣，放在亚克力胶囊上很难看。这里统一画成 24×24 坐标系的
/// 填色几何体，按目标尺寸等比缩放。</para>
/// <para>所有几何体在类型初始化时构造并冻结：图标随天气状态切换，但不该在每次刷新时重建。</para>
/// </remarks>
internal static class WeatherIcons
{
    /// <summary>晴天：实心太阳加八条射线。</summary>
    private static readonly Geometry Clear = BuildClear();

    /// <summary>多云：太阳露出一角，云挡在前方。</summary>
    private static readonly Geometry PartlyCloudy = BuildPartlyCloudy();

    /// <summary>阴天：一朵完整的云。</summary>
    private static readonly Geometry Cloudy = BuildCloud();

    /// <summary>雾：云下两条横线。</summary>
    private static readonly Geometry Fog = BuildFog();

    /// <summary>雨：云下三滴雨。</summary>
    private static readonly Geometry Rain = BuildRain();

    /// <summary>雪：云下三个雪点。</summary>
    private static readonly Geometry Snow = BuildSnow();

    /// <summary>雷雨：云下一道闪电。</summary>
    private static readonly Geometry Thunderstorm = BuildThunder();

    /// <summary>大风：三条长短不一的横线。</summary>
    private static readonly Geometry Windy = BuildWindy();

    /// <summary>未知天气：一个圆点。</summary>
    private static readonly Geometry Unknown = BuildUnknown();

    /// <summary>取天气状态对应的图标几何体。</summary>
    /// <param name="condition">归一化后的天气状态。</param>
    /// <returns>已冻结的几何体，可以直接赋给 <see cref="System.Windows.Shapes.Path.Data"/>。</returns>
    public static Geometry For(WeatherCondition condition) => condition switch
    {
        WeatherCondition.Clear => Clear,
        WeatherCondition.PartlyCloudy => PartlyCloudy,
        WeatherCondition.Cloudy => Cloudy,
        WeatherCondition.Fog => Fog,
        WeatherCondition.Drizzle => Rain,
        WeatherCondition.Rain => Rain,
        WeatherCondition.Snow => Snow,
        WeatherCondition.Thunderstorm => Thunderstorm,
        WeatherCondition.Windy => Windy,
        _ => Unknown,
    };

    /// <summary>云朵轮廓，供阴 / 雨 / 雪 / 雷几种图标复用；每次调用返回新实例，便于并集运算。</summary>
    private static PathGeometry CloudPath() => PathGeometry.CreateFromGeometry(Geometry.Parse(
        "M7,17.6 A4.1,4.1 0 0 1 7.4,9.5 A5.4,5.4 0 0 1 17.2,9.9 A3.7,3.7 0 0 1 16.9,17.6 Z"));

    private static GeometryGroup BuildClear()
    {
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        group.Children.Add(new EllipseGeometry(new Point(12, 12), 4.8, 4.8));

        for (int index = 0; index < 8; index++)
        {
            group.Children.Add(new RectangleGeometry(new Rect(11.1, 1.4, 1.8, 3.1))
            {
                Transform = new RotateTransform(index * 45.0, 12, 12),
            });
        }

        group.Freeze();
        return group;
    }

    private static PathGeometry BuildCloud()
    {
        PathGeometry cloud = CloudPath();
        cloud.Freeze();
        return cloud;
    }

    private static Geometry BuildPartlyCloudy()
    {
        var sun = new EllipseGeometry(new Point(8.6, 8.0), 4.2, 4.2);

        // 并集让云自然挡住太阳的下半部分，读起来就是「多云」。
        Geometry merged = Geometry.Combine(sun, CloudPath(), GeometryCombineMode.Union, null);
        merged.Freeze();
        return merged;
    }

    private static GeometryGroup BuildFog()
    {
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        group.Children.Add(CloudPath());
        group.Children.Add(Bar(new Rect(6.0, 18.6, 12.0, 1.8)));
        group.Children.Add(Bar(new Rect(8.0, 21.6, 8.0, 1.8)));
        group.Freeze();
        return group;
    }

    private static GeometryGroup BuildRain()
    {
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        group.Children.Add(CloudPath());

        for (int index = 0; index < 3; index++)
        {
            group.Children.Add(new EllipseGeometry(new Point(8.6 + (index * 3.4), 20.2), 1.15, 1.7));
        }

        group.Freeze();
        return group;
    }

    private static GeometryGroup BuildSnow()
    {
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        group.Children.Add(CloudPath());

        for (int index = 0; index < 3; index++)
        {
            group.Children.Add(new EllipseGeometry(new Point(8.6 + (index * 3.4), 20.4), 1.35, 1.35));
        }

        group.Freeze();
        return group;
    }

    private static Geometry BuildThunder()
    {
        var bolt = new PathFigure { StartPoint = new Point(13.4, 17.4), IsClosed = true, IsFilled = true };
        bolt.Segments.Add(new PolyLineSegment(
            [
                new Point(9.2, 17.4),
                new Point(11.8, 22.0),
                new Point(10.4, 22.0),
                new Point(14.0, 23.4),
                new Point(11.0, 17.4),
            ],
            isStroked: false));

        Geometry merged = Geometry.Combine(
            CloudPath(),
            new PathGeometry([bolt]),
            GeometryCombineMode.Union,
            null);

        merged.Freeze();
        return merged;
    }

    private static GeometryGroup BuildWindy()
    {
        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        group.Children.Add(Bar(new Rect(4.0, 6.6, 14.0, 1.9)));
        group.Children.Add(Bar(new Rect(7.5, 11.2, 12.5, 1.9)));
        group.Children.Add(Bar(new Rect(4.0, 15.8, 9.5, 1.9)));
        group.Freeze();
        return group;
    }

    private static EllipseGeometry BuildUnknown()
    {
        var geometry = new EllipseGeometry(new Point(12, 12), 4.2, 4.2);
        geometry.Freeze();
        return geometry;
    }

    /// <summary>圆头横条，用于雾与风这类线性元素的圆角收尾。</summary>
    /// <param name="rect">条带矩形。</param>
    private static RectangleGeometry Bar(Rect rect) => new RectangleGeometry(rect, 0.95, 0.95);
}
