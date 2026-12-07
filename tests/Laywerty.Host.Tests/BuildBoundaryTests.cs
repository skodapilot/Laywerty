using System.Reflection;
using System.Runtime.Versioning;
using Laywerty.Tests;

namespace Laywerty.Host.Tests;

public class BuildBoundaryTests
{
    [Fact]
    public void DesktopIsSingleWindowsExecutableDependingOnCore()
    {
        const string hostName = "Laywerty";
        Assert.True(File.Exists(Path.Combine(AppContext.BaseDirectory, $"{hostName}.dll")),
            "The Windows host assembly must be present.");
        Assembly assembly = Assembly.Load(hostName);

        Assert.Equal(".NETCoreApp,Version=v10.0", assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName);
        Assert.StartsWith("Windows", assembly.GetCustomAttribute<TargetPlatformAttribute>()?.PlatformName);
        BuildBoundaryAssertions.HasProjectDependencies(assembly, "Laywerty.Core");
        Assert.NotNull(assembly.EntryPoint);
    }
}
