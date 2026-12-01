using System.Reflection;
using Pawland.Core.Settings;

namespace Pawland.Tests;

/// <summary>
/// 配置模型本身的约束：默认值、实例独立性与「不出现敏感字段」这条红线（ADR-0005）。
/// </summary>
public sealed class PawlandSettingsTests
{
    [Fact]
    public void CreateDefault_ReturnsExpectedDefaults()
    {
        PawlandSettings settings = PawlandSettings.CreateDefault();

        Assert.Equal(PawlandSettings.CurrentVersion, settings.Version);
        Assert.False(settings.Startup.RunAtStartup);
        Assert.True(settings.Startup.CloseToTray);
        Assert.True(settings.Pet.Visible);
        Assert.True(settings.Island.WeatherCapsuleEnabled);
        Assert.True(settings.Island.AiQuotaCapsuleEnabled);
    }

    [Fact]
    public void CreateDefault_ReturnsIndependentInstances()
    {
        PawlandSettings first = PawlandSettings.CreateDefault();
        PawlandSettings second = PawlandSettings.CreateDefault();

        first.Pet.Visible = false;

        Assert.True(second.Pet.Visible);
        Assert.NotSame(first.Pet, second.Pet);
        Assert.NotSame(first.Startup, second.Startup);
        Assert.NotSame(first.Island, second.Island);
    }

    [Fact]
    public void SettingsModel_ContainsNoCredentialFields()
    {
        string[] forbidden = ["token", "secret", "password", "credential", "apikey", "cookie", "session"];

        foreach (PropertyInfo property in EnumerateSettingsProperties(typeof(PawlandSettings)))
        {
            string name = property.Name.ToLowerInvariant();
            Assert.DoesNotContain(forbidden, word => name.Contains(word, StringComparison.Ordinal));
            Assert.NotEqual(typeof(string), property.PropertyType);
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
        var visited = new HashSet<Type>();

        foreach (PropertyInfo property in root.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            yield return property;

            Type type = property.PropertyType;
            if (type.Assembly != root.Assembly || !visited.Add(type))
            {
                continue;
            }

            foreach (PropertyInfo nested in EnumerateSettingsProperties(type))
            {
                yield return nested;
            }
        }
    }
}
