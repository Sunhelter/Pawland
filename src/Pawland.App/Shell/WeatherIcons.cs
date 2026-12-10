using System.Windows;
using System.Windows.Media;
using Pawland.Core.Capsules;

namespace Pawland.App.Shell;

/// <summary>
/// 天气矢量图标
/// </summary>
internal static class WeatherIcons
{
    private static readonly Geometry Clear = BuildClear();

    private static readonly Geometry PartlyCloudy = BuildPartlyCloudy();

    private static readonly Geometry Cloudy = BuildCloud();

    private static readonly Geometry Fog = BuildFog();

    private static readonly Geometry Rain = BuildRain();

    private static readonly Geometry Snow = BuildSnow();

    private static readonly Geometry Thunderstorm = BuildThunder();

    private static readonly Geometry Windy = BuildWindy();

    private static readonly Geometry Unknown = BuildUnknown();

    // 文字符号在小字号下笔画粘连，改用矢量。
    // 构造一次并冻结，不随刷新重建。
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

    // 阴 / 雨 / 雪 / 雷复用，每次返回新实例。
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

        // 并集让云挡住太阳下半部分。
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

    // 圆头横条。
    private static RectangleGeometry Bar(Rect rect) => new(rect, 0.95, 0.95);
}
