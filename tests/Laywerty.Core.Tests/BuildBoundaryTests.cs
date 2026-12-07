using System.Reflection;
using System.Runtime.Versioning;
using Laywerty.Tests;

namespace Laywerty.Core.Tests;

public class BuildBoundaryTests
{
    [Fact]
    public void CoreIsPortableAndIndependent()
    {
        Assembly assembly = Assembly.Load("Laywerty.Core");

        Assert.Equal(".NETCoreApp,Version=v10.0", assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName);
        Assert.Null(assembly.GetCustomAttribute<TargetPlatformAttribute>());
        BuildBoundaryAssertions.HasProjectDependencies(assembly);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(),
            reference => reference.Name is "Laywerty" or "Laywerty.Windows");
    }
}
