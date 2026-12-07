using System.Reflection;
using System.Text.Json;

namespace Laywerty.Tests;

internal static class BuildBoundaryAssertions
{
    public static void HasProjectDependencies(Assembly assembly, params string[] expected)
    {
        // Неиспользуемая ссылка ProjectReference может отсутствовать в метаданных сборки. Манифест
        // зависимостей тестового хоста сохраняет граф собранных проектов.
        string manifestPath = Path.ChangeExtension(typeof(BuildBoundaryAssertions).Assembly.Location, ".deps.json");
        using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
        JsonElement root = manifest.RootElement;
        JsonElement libraries = root.GetProperty("libraries");
        string target = root.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
        JsonElement project = root.GetProperty("targets").GetProperty(target)
            .EnumerateObject()
            .Single(entry => entry.Name.StartsWith(assembly.GetName().Name + "/", StringComparison.Ordinal)
                && libraries.GetProperty(entry.Name).GetProperty("type").GetString() == "project")
            .Value;

        string[] dependencies = project.TryGetProperty("dependencies", out JsonElement entries)
            ? entries.EnumerateObject()
                .Where(entry => libraries.GetProperty($"{entry.Name}/{entry.Value.GetString()}")
                    .GetProperty("type").GetString() == "project")
                .Select(entry => entry.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray()
            : [];

        Assert.Equal(expected, dependencies);
    }
}
