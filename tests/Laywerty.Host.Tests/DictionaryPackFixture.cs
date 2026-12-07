using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Laywerty.Host.Tests;

internal static class DictionaryPackFixture
{
    public static void WriteBase(string directory, string english = "hello\nworld\n", string russian = "привет\nмир\n") =>
        Write(directory, "base.lwdpack", "language.base", new()
        {
            ["en_US.txt"] = english,
            ["ru_RU.txt"] = russian
        });

    public static void WriteTechnical(string directory, string english, string russian, string protectedTerms) =>
        Write(directory, "technical.lwdpack", "technical.general", new()
        {
            ["technical-en.txt"] = english,
            ["technical-ru.txt"] = russian,
            ["technical-protected.txt"] = protectedTerms
        });

    private static void Write(string directory, string name, string id, Dictionary<string, string> texts)
    {
        texts["LICENSE.txt"] = "Test data";
        texts["sources.json"] = "{}";
        var files = texts.ToDictionary(pair => pair.Key, pair => Encoding.UTF8.GetBytes(pair.Value));
        using var stream = File.Create(Path.Combine(directory, name));
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        WriteEntry("manifest.json", JsonSerializer.SerializeToUtf8Bytes(new
        {
            formatVersion = 1,
            indexVersion = 0,
            id,
            version = "1.0.0",
            files = files.Select(pair => new
            {
                name = pair.Key,
                size = pair.Value.Length,
                sha256 = Convert.ToHexString(SHA256.HashData(pair.Value))
            })
        }));
        foreach (var pair in files)
            WriteEntry(pair.Key, pair.Value);

        void WriteEntry(string entryName, byte[] bytes)
        {
            using var entry = archive.CreateEntry(entryName).Open();
            entry.Write(bytes);
        }
    }
}
