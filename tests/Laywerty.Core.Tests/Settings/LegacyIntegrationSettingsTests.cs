using System.Text.Json.Nodes;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Tests.Settings;

public sealed class LegacyIntegrationSettingsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"Laywerty-Mode-{Guid.NewGuid():N}");
    private string FilePath => Path.Combine(directory, "settings.json");

    [Theory]
    [InlineData("tsf")]
    [InlineData("background")]
    public void ObsoleteIntegrationChoiceIsIgnoredAndRemovedOnSave(string storedValue)
    {
        var store = new SettingsStore(FilePath);
        store.Save(new SwitcherSettings { ThemePreference = ThemePreference.Dark });
        var document = JsonNode.Parse(File.ReadAllText(FilePath))!;
        document["settings"]!["inputIntegration"] = storedValue;
        File.WriteAllText(FilePath, document.ToJsonString());

        var settings = store.Load();
        Assert.Equal(ThemePreference.Dark, settings.ThemePreference);
        store.Save(settings);
        Assert.False(JsonNode.Parse(File.ReadAllText(FilePath))!["settings"]!.AsObject().ContainsKey("inputIntegration"));
        Assert.Equal(ThemePreference.Dark, store.Load().ThemePreference);
    }

    [Fact]
    public void InvalidObsoleteIntegrationChoiceIsRejected()
    {
        var store = new SettingsStore(FilePath);
        store.Save(new SwitcherSettings());
        var document = JsonNode.Parse(File.ReadAllText(FilePath))!;
        document["settings"]!["inputIntegration"] = "invalid";
        File.WriteAllText(FilePath, document.ToJsonString());
        Assert.Throws<InvalidDataException>(store.Load);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
