using System.Reflection;
using System.Runtime.Versioning;
using Laywerty.Tests;

namespace Laywerty.Windows.Tests;

public class BuildBoundaryTests
{
    [Fact]
    public void WindowsServicesBelongToTheRunnableApplication()
    {
        Assembly assembly = typeof(Laywerty.Windows.Layouts.WindowsLayoutService).Assembly;

        Assert.Equal(".NETCoreApp,Version=v10.0", assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName);
        Assert.StartsWith("Windows", assembly.GetCustomAttribute<TargetPlatformAttribute>()?.PlatformName);
        BuildBoundaryAssertions.HasProjectDependencies(assembly, "Laywerty.Core");
        Assert.Equal("Laywerty", assembly.GetName().Name);
        Assert.NotNull(assembly.EntryPoint);
    }
}
