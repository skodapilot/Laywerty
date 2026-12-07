using System.Text.Json.Nodes;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Tests.Settings;

public sealed class ProtectedLayoutSettingsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"Laywerty-ProtectedLayout-{Guid.NewGuid():N}");

    [Fact]
    public void ExistingSettingsWithoutProtectedLayoutPermissionDefaultToDenied()
    {
        string path = Path.Combine(directory, "settings.json");
        var store = new SettingsStore(path);
        store.Save(new SwitcherSettings { IsManualLayoutInProtectedFieldsEnabled = true });
        var document = JsonNode.Parse(File.ReadAllText(path))!;
        document["settings"]!.AsObject().Remove("isManualLayoutInProtectedFieldsEnabled");
        File.WriteAllText(path, document.ToJsonString());

        Assert.False(store.Load().IsManualLayoutInProtectedFieldsEnabled);
    }

    public void Dispose()
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}
