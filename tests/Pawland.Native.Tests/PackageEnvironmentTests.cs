using Pawland.Native.Hosting;

namespace Pawland.Native.Tests;

/// <summary>
/// MSIX 打包环境探测与默认目录解析测试
/// </summary>
public sealed class PackageEnvironmentTests
{
    [Fact]
    public void IsPackaged_InTestHost_ReturnsFalse()
    {
        Assert.False(PackageEnvironment.IsPackaged());
        Assert.Null(PackageEnvironment.TryGetPackagedRoamingDirectory("Pawland"));
    }

    [Fact]
    public void ResolvePackagedRoamingDirectory_WhenPackagedWithValidCachePath_MapsToLocalCacheRoaming()
    {
        string? resolved = PackageEnvironment.ResolvePackagedRoamingDirectory(
            "Pawland",
            isPackaged: true,
            static () => @"C:\Users\Demo\AppData\Local\Packages\5525Sunhelter.Pawland_test\LocalCache");

        Assert.Equal(
            @"C:\Users\Demo\AppData\Local\Packages\5525Sunhelter.Pawland_test\LocalCache\Roaming\Pawland",
            resolved);
    }

    [Fact]
    public void ResolvePackagedRoamingDirectory_WhenUnpackaged_ReturnsNullWithoutQueryingProvider()
    {
        bool invoked = false;
        string? resolved = PackageEnvironment.ResolvePackagedRoamingDirectory(
            "Pawland",
            isPackaged: false,
            () =>
            {
                invoked = true;
                return @"C:\Users\Demo\AppData\Local\Packages\Test\LocalCache";
            });

        Assert.Null(resolved);
        Assert.False(invoked);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Pawland|Bad")]
    public void ResolvePackagedRoamingDirectory_WhenFolderNameInvalid_ReturnsNull(string folderName)
    {
        string? resolved = PackageEnvironment.ResolvePackagedRoamingDirectory(
            folderName,
            isPackaged: true,
            static () => @"C:\Users\Demo\AppData\Local\Packages\Test\LocalCache");

        Assert.Null(resolved);
    }

    [Fact]
    public void ResolvePackagedRoamingDirectory_WhenProviderReturnsBlankOrThrows_ReturnsNullSafely()
    {
        string? blankResult = PackageEnvironment.ResolvePackagedRoamingDirectory(
            "Pawland",
            isPackaged: true,
            static () => "   ");

        string? exceptionResult = PackageEnvironment.ResolvePackagedRoamingDirectory(
            "Pawland",
            isPackaged: true,
            static () => throw new InvalidOperationException("No package identity."));

        Assert.Null(blankResult);
        Assert.Null(exceptionResult);
    }
}
