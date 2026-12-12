using System.Reflection;
using Pawland.Core.Forms;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 配置模型本身的约束：默认值、实例独立性与「不出现敏感字段」这条红线（ADR-0005）。
/// </summary>
[Collection("PawlandPaths")]
public sealed class PawlandSettingsTests
{
    [Fact]
    public void CreateDefault_ReturnsExpectedDefaults()
    {
        PawlandSettings settings = PawlandSettings.CreateDefault();

        Assert.Equal(PawlandSettings.CurrentVersion, settings.Version);
        Assert.Equal(AppThemeMode.System, settings.ThemeMode);
        Assert.False(settings.Startup.RunAtStartup);
        Assert.True(settings.Startup.CloseToTray);
        Assert.True(settings.Island.WeatherCapsuleEnabled);
        Assert.True(settings.Island.AiQuotaCapsuleEnabled);
        Assert.Equal(IslandPositionMode.Docked, settings.Island.PositionMode);
        Assert.Equal(IslandAppearance.NotchAttached, settings.Island.Appearance);
    }

    [Fact]
    public void CreateDefault_WithoutRememberedFreePosition()
    {
        PawlandSettings settings = PawlandSettings.CreateDefault();

        Assert.Null(settings.Island.X);
        Assert.Null(settings.Island.Y);
    }

    [Fact]
    public void CreateDefault_ReturnsIndependentInstances()
    {
        PawlandSettings first = PawlandSettings.CreateDefault();
        PawlandSettings second = PawlandSettings.CreateDefault();

        first.Island.WeatherCapsuleEnabled = false;

        Assert.True(second.Island.WeatherCapsuleEnabled);
        Assert.NotSame(first.Startup, second.Startup);
        Assert.NotSame(first.Island, second.Island);
        Assert.NotSame(first.Diagnostics, second.Diagnostics);
    }

    [Fact]
    public void Normalize_UndefinedThemeMode_FallsBackToSystem()
    {
        var settings = new PawlandSettings { ThemeMode = (AppThemeMode)99 };

        typeof(PawlandSettings)
            .GetMethod("Normalize", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(settings, null);

        Assert.Equal(AppThemeMode.System, settings.ThemeMode);
    }

    [Fact]
    public void SettingsModel_ContainsNoCredentialFields()
    {
        string[] forbidden =
        [
            "token", "secret", "password", "credential", "apikey", "api_key", "cookie", "session", "auth", "bearer",
        ];

        foreach (PropertyInfo property in EnumerateSettingsProperties(typeof(PawlandSettings)))
        {
            string name = property.Name.ToLowerInvariant();
            Assert.DoesNotContain(forbidden, word => name.Contains(word, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void PawlandPaths_PointAtAppDataPawlandFolder()
    {
        string expectedDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            PawlandPaths.AppFolderName);

        Assert.Equal(expectedDirectory, PawlandPaths.SettingsDirectory);
        Assert.Equal(Path.Combine(expectedDirectory, "settings.json"), PawlandPaths.SettingsFile);
    }

    /// <summary>递归遍历配置模型的分组类型，供敏感字段扫描使用。</summary>
    private static IEnumerable<PropertyInfo> EnumerateSettingsProperties(Type root)
    {
        var visited = new HashSet<Type> { root };
        return EnumerateProperties(root, visited);
    }

    /// <summary>递归收集公开实例属性；<paramref name="visited"/> 跨层共享以防循环引用。</summary>
    private static IEnumerable<PropertyInfo> EnumerateProperties(Type type, HashSet<Type> visited)
    {
        foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            yield return property;

            Type nested = property.PropertyType;
            if (nested.Assembly != type.Assembly || !visited.Add(nested))
            {
                continue;
            }

            foreach (PropertyInfo child in EnumerateProperties(nested, visited))
            {
                yield return child;
            }
        }
    }
}
