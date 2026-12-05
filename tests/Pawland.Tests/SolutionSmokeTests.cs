using System.Reflection;

namespace Pawland.Tests;

/// <summary>
/// 工程骨架冒烟测试：确认测试宿主可运行且测试项目已正确引用 Pawland.Core。
/// </summary>
public sealed class SolutionSmokeTests
{
    [Fact]
    public void CoreAssembly_IsReferenced()
    {
        Assembly assembly = Assembly.Load("Pawland.Core");

        Assert.NotNull(assembly);
    }
}
