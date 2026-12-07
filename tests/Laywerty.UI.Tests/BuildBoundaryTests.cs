using System.Reflection;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Laywerty.Views;
using Laywerty.Tests;

namespace Laywerty.UI.Tests;

public class BuildBoundaryTests
{
    [Fact]
    public void AvaloniaViewsBelongToTheRunnableApplication()
    {
        Assembly assembly = typeof(App).Assembly;

        Assert.Equal(".NETCoreApp,Version=v10.0", assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName);
        Assert.StartsWith("Windows", assembly.GetCustomAttribute<TargetPlatformAttribute>()?.PlatformName);
        BuildBoundaryAssertions.HasProjectDependencies(assembly, "Laywerty.Core");
        Assert.NotNull(assembly.EntryPoint);
        Assert.True(typeof(Application).IsAssignableFrom(typeof(App)));
        Assert.True(typeof(Window).IsAssignableFrom(typeof(SettingsWindow)));
        Assert.Same(assembly, typeof(SettingsWindow).Assembly);
        Assert.Null(assembly.GetType("Laywerty.Views.OwnedEditorWindow"));
        Assert.Null(assembly.GetType("Laywerty.OwnedEditor"));
    }
}
