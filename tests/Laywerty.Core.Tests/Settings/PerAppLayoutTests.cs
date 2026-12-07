using Laywerty.Core.Settings;

namespace Laywerty.Core.Tests.Settings;

public class PerAppLayoutTests
{
    private static readonly string[] ActiveLayouts = ["en", "ru"];

    [Fact]
    public void DisabledFeatureNeitherRemembersNorResolves()
    {
        var settings = new SwitcherSettings();
        var service = new PerAppLayoutService(settings);
        service.SetOverride("editor", "ru");
        Assert.False(service.RememberCurrentLayout("editor", "en", ActiveLayouts));
        Assert.Empty(settings.RememberedLayouts);
        Assert.Null(service.ResolveLayout("editor", ActiveLayouts));
    }

    [Fact]
    public void EligibleManualOverrideWinsAndIneligibleOverrideFallsBackToRemembered()
    {
        var settings = new SwitcherSettings { IsPerAppLayoutEnabled = true };
        var service = new PerAppLayoutService(settings);
        Assert.True(service.RememberCurrentLayout("editor", "en", ActiveLayouts));
        Assert.Equal("en", service.ResolveLayout("editor", ActiveLayouts));
        service.SetOverride("editor", "ru");
        Assert.Equal("ru", service.ResolveLayout("editor", ActiveLayouts));
        Assert.Equal("en", service.ResolveLayout("editor", ["en"]));
        Assert.Null(service.ResolveLayout("editor", ["other"]));
        service.RemoveOverride("editor");
        Assert.Equal("en", service.ResolveLayout("editor", ActiveLayouts));
    }

    [Fact]
    public void RememberOnlyEligibleLayoutAndNeverOverwriteWithIneligibleOrMissingIdentity()
    {
        var settings = new SwitcherSettings { IsPerAppLayoutEnabled = true };
        var service = new PerAppLayoutService(settings);
        Assert.True(service.RememberCurrentLayout("editor", "ru", ActiveLayouts));
        Assert.False(service.RememberCurrentLayout("editor", "other", ActiveLayouts));
        Assert.False(service.RememberCurrentLayout(null, "en", ActiveLayouts));
        Assert.False(service.RememberCurrentLayout("editor", null, ActiveLayouts));
        Assert.False(service.RememberCurrentLayout("editor", "ru", ActiveLayouts));
        Assert.Equal("ru", service.ResolveLayout("editor", ActiveLayouts));
        Assert.Null(service.ResolveLayout("Editor", ActiveLayouts));
        Assert.Null(service.ResolveLayout(null, ActiveLayouts));
        settings.RememberedLayouts.Clear();
        Assert.True(service.RememberCurrentLayout("editor", "ru", ActiveLayouts));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ReplacementLayoutMapRetainsExactIdentityAndOwnsItsEntries(bool manual, bool ignoreCase)
    {
        var source = new Dictionary<string, string>(
            ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal) { ["App"] = "en" };
        var settings = new SwitcherSettings { IsPerAppLayoutEnabled = true };
        if (manual)
            settings.ManualLayoutOverrides = source;
        else
            settings.RememberedLayouts = source;
        var service = new PerAppLayoutService(settings);

        Assert.Equal("en", service.ResolveLayout("App", ActiveLayouts));
        Assert.Null(service.ResolveLayout("app", ActiveLayouts));
        if (manual)
            service.SetOverride("app", "ru");
        else
            Assert.True(service.RememberCurrentLayout("app", "ru", ActiveLayouts));
        Assert.Single(source);
        source.Clear();
        Assert.Equal("en", service.ResolveLayout("App", ActiveLayouts));
        Assert.Equal("ru", service.ResolveLayout("app", ActiveLayouts));
    }
}
