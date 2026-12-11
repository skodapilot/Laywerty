using System.Collections.Immutable;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Tests.Settings;

public class AppIdentityTests
{
    [Theory]
    [InlineData("notepad.exe", "notepad.exe")]
    [InlineData("  Notepad.EXE  ", "notepad.exe")]
    [InlineData(@"C:\Windows\System32\notepad.exe", "notepad.exe")]
    [InlineData("\"C:\\Program Files\\Telegram Desktop\\Telegram.exe\"", "telegram.exe")]
    [InlineData("/opt/apps/Editor.exe", "editor.exe")]
    [InlineData("Telegram", "telegram.exe")]
    [InlineData("app.0", "app.0")]
    public void NormalizesExecutableFileName(string input, string expected) =>
        Assert.Equal(expected, AppIdentity.Normalize(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\Games\")]
    [InlineData("\"\"")]
    [InlineData("bad\u0001name.exe")]
    public void RejectsValuesWithoutFileName(string? input) =>
        Assert.Null(AppIdentity.Normalize(input));

    [Fact]
    public void ExcludedApplicationsUseNormalizedIdentity()
    {
        var settings = new SwitcherSettings
        {
            GameModeDeniedApps = ImmutableHashSet.Create(@"C:\Games\Game.EXE", "game.exe", "Editor")
        };

        Assert.Equal(new[] { "editor.exe", "game.exe" }, settings.GameModeDeniedApps.Order());
        settings.GameModeDeniedApps = settings.GameModeDeniedApps.Remove("editor.exe");
        Assert.Equal(new[] { "game.exe" }, settings.GameModeDeniedApps);
    }
}
