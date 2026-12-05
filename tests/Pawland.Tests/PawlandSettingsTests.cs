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
        Assert.True(settings.Island.WeatherCapsuleEnabled);
        Assert.True(settings.Island.AiQuotaCapsuleEnabled);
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

    [Fact]
    public void PetSettings_Normalize_ResetsTransientAndUndefinedFormsToFree()
    {
        foreach (PetForm transient in new[] { PetForm.Dragging, PetForm.Snapping, (PetForm)99 })
        {
            var pet = new PetSettings { Form = transient };
            InvokePetNormalize(pet);
            Assert.Equal(PetForm.Free, pet.Form);
        }

        foreach (PetForm stable in new[] { PetForm.Free, PetForm.Islanded })
        {
            var pet = new PetSettings { Form = stable };
            InvokePetNormalize(pet);
            Assert.Equal(stable, pet.Form);
        }
    }

    [Fact]
    public void PetSettings_Normalize_ClearsNonFiniteCoordinates()
    {
        var invalid = new PetSettings
        {
            X = double.NaN,
            Y = double.PositiveInfinity,
        };
        InvokePetNormalize(invalid);

        Assert.Null(invalid.X);
        Assert.Null(invalid.Y);

        var negativeInf = new PetSettings
        {
            X = double.NegativeInfinity,
            Y = 320.5,
        };
        InvokePetNormalize(negativeInf);

        Assert.Null(negativeInf.X);
        Assert.Equal(320.5, negativeInf.Y);
    }

    private static void InvokePetNormalize(PetSettings pet)
        => typeof(PetSettings)
            .GetMethod("Normalize", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(pet, null);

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
