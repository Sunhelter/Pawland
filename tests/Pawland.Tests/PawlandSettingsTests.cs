using System.Reflection;
using Pawland.Core.Forms;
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
        Assert.False(settings.Island.WeatherCapsuleEnabled);
        Assert.False(settings.Island.AiQuotaCapsuleEnabled);
    }

    [Fact]
    public void CreateDefault_WithoutPinnedIsland()
    {
        PawlandSettings settings = PawlandSettings.CreateDefault();

        // 默认没有与小猫解耦的常驻岛，也没有岛的位置记忆。
        Assert.False(settings.Island.Pinned);
        Assert.Null(settings.Island.X);
        Assert.Null(settings.Island.Y);
    }

    [Fact]
    public void CreateDefault_WithoutRememberedPosition()
    {
        PawlandSettings settings = PawlandSettings.CreateDefault();

        // 没有位置记忆时由宿主回落到主屏右下角（ADR-0002）。
        Assert.Equal(PetForm.Free, settings.Pet.Form);
        Assert.Null(settings.Pet.X);
        Assert.Null(settings.Pet.Y);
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
