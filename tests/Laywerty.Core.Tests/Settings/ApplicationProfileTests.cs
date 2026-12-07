using Laywerty.Core.Settings;
using Laywerty.Core.Detection;

namespace Laywerty.Core.Tests.Settings;

public class ApplicationProfileTests
{
    [Fact]
    public void ModeOnlyProfilesAreRetainedAndFlagsRemainIndependent()
    {
        var settings = new SwitcherSettings();
        var service = new ExceptionsService(settings);
        var profile = new ApplicationProfile(false, false, false) { Mode = CorrectionMode.Conservative };
        service.SetProfile("editor", profile);
        Assert.Equal(profile, service.ProfileFor("editor"));
        Assert.Equal(CorrectionMode.Inherit, service.ModeFor("Editor"));
        Assert.Equal(CorrectionMode.Conservative, service.ModeFor("editor"));
        service.AddAppException("editor");
        Assert.Equal(profile with { BlockAutoSwitch = true }, service.ProfileFor("editor"));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            service.SetProfile("editor", profile with { Mode = (CorrectionMode)99 }));
        Assert.Equal(profile with { BlockAutoSwitch = true }, service.ProfileFor("editor"));
        service.SetProfile("editor", service.ProfileFor("editor")! with { Mode = CorrectionMode.Inherit });
        Assert.Equal(new ApplicationProfile(), service.ProfileFor("editor"));
        service.RemoveAppException("editor");
        Assert.Null(service.ProfileFor("editor"));
    }
    [Fact]
    public void ProfilesHaveIndependentFlagsAndCompatibilityExceptionsPreserveOtherFlags()
    {
        var service = new ExceptionsService(new SwitcherSettings());
        service.SetProfile("editor", new ApplicationProfile(false, true, true));
        Assert.False(service.BlocksAutoSwitch("editor"));
        Assert.True(service.BlocksInstantCorrection("editor"));
        Assert.True(service.BlocksHotkeys("editor"));

        service.AddAppException("editor");
        service.AddAppException("terminal");
        service.RemoveAppException("editor");
        Assert.Equal(new ApplicationProfile(false, true, true), service.ProfileFor("editor"));
        Assert.Equal(new ApplicationProfile(true, false, false), service.ProfileFor("terminal"));

        service.RemoveAppException("terminal");
        Assert.Null(service.ProfileFor("terminal"));
        service.SetProfile("editor", new ApplicationProfile(false, false, false));
        Assert.Null(service.ProfileFor("editor"));
    }

    [Fact]
    public void ProfileRemovalAndIdentityAreExact()
    {
        var service = new ExceptionsService(new SwitcherSettings());
        service.SetProfile("App", new ApplicationProfile(false, false, true));
        service.SetProfile("app", new ApplicationProfile());
        service.RemoveProfiles(["App"]);

        Assert.Null(service.ProfileFor("App"));
        Assert.True(service.BlocksAutoSwitch("app"));
        Assert.False(service.BlocksInstantCorrection("unknown"));
        Assert.False(service.BlocksHotkeys("unknown"));
        Assert.Throws<ArgumentException>(() => service.SetProfile(" ", new ApplicationProfile()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReplacementProfileMapRetainsExactIdentityAndOwnsItsEntries(bool ignoreCase)
    {
        var source = new Dictionary<string, ApplicationProfile>(
            ignoreCase ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        {
            ["App"] = new(false, false, true)
        };
        var settings = new SwitcherSettings { AppProfiles = source };
        var service = new ExceptionsService(settings);

        Assert.True(service.BlocksHotkeys("App"));
        Assert.Null(service.ProfileFor("app"));
        service.AddAppException("app");
        Assert.Equal(new ApplicationProfile(false, false, true), service.ProfileFor("App"));
        Assert.Equal(new ApplicationProfile(true, false, false), service.ProfileFor("app"));
        Assert.Single(source);
        source.Clear();
        service.RemoveProfiles(["App"]);
        Assert.Null(service.ProfileFor("App"));
        Assert.True(service.BlocksAutoSwitch("app"));
    }

    [Theory]
    [InlineData("hello", true)]
    [InlineData(" Привет ", true)]
    [InlineData("a", false)]
    [InlineData("123", false)]
    [InlineData("a1", true)]
    [InlineData("abcdefghijklmnopqrst", true)]
    [InlineData("abcdefghijklmnopqrstu", false)]
    [InlineData("key=value", false)]
    [InlineData("path/file", false)]
    [InlineData("path\\file", false)]
    [InlineData("a%1", false)]
    public void WordExceptionValidationMatchesUpstream(string word, bool valid)
    {
        var settings = new SwitcherSettings();
        var service = new ExceptionsService(settings);

        Assert.Equal(valid, ExceptionsService.IsValidException(word));
        Assert.Equal(valid, service.AddWordException(word));
        Assert.Equal(valid, service.IsWordExcepted(word));
        Assert.Equal(valid ? 1 : 0, settings.WordExceptions.Count);
    }

    [Fact]
    public void NormalizedExceptionLookupsShareSettingsAndSupportRemoval()
    {
        var settings = new SwitcherSettings();
        var first = new ExceptionsService(settings);
        var second = new ExceptionsService(settings);
        first.AddWordException("  ПРИВЕТ  ");
        first.AddWordException("привет");

        Assert.Equal(new[] { "привет" }, settings.WordExceptions);
        Assert.True(second.IsWordExcepted("Привет"));
        second.RemoveWordException(" ПРИВЕТ ");
        Assert.False(first.IsWordExcepted("привет"));
    }

    [Fact]
    public void LearnedExceptionsAllowExistingKeyUpdatesAtCapAndCaseInsensitiveRemoval()
    {
        var settings = new SwitcherSettings();
        var service = new ExceptionsService(settings);
        for (int index = 0; index < 1000; index++)
            Assert.True(service.LearnException($"WORD{index}", $"TARGET{index}"));

        Assert.Equal(1000, settings.AutoLearned.Count);
        Assert.False(service.LearnException("overflow", "value"));
        Assert.False(service.IsAutoLearned("overflow"));
        Assert.True(service.LearnException("word0", "НОВОЕ"));
        Assert.Equal("новое", settings.AutoLearned["word0"]);
        Assert.True(service.IsAutoLearned("WORD0"));
        Assert.Equal(1000, settings.AutoLearned.Count);
        service.RemoveAutoLearned("WORD0");
        Assert.False(service.IsAutoLearned("word0"));
        Assert.True(service.LearnException("overflow", "value"));
        Assert.Equal(1000, settings.AutoLearned.Count);
    }
}
