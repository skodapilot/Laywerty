using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Tests.Dictionaries;

public class TechnicalDictionaryPackTests
{
    [Fact]
    public void LoadsExactLanguageEvidenceAndProtection()
    {
        using var stream = CreatePack();
        var vocabulary = DictionaryPack.LoadTechnical(stream);

        Assert.True(vocabulary.Contains(Language.Russian, "Архитектура"));
        Assert.True(vocabulary.Contains(Language.English, "nullability"));
        Assert.True(vocabulary.IsProtected("ASYNC"));
        Assert.False(vocabulary.Contains(Language.English, "async"));
        Assert.False(vocabulary.Contains(Language.English, "nullabil"));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("index")]
    [InlineData("hash")]
    [InlineData("size")]
    [InlineData("duplicate")]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("invalidUtf8")]
    public void RejectsInvalidPackage(string defect)
    {
        using var stream = CreatePack(defect);

        Assert.Throws<InvalidDataException>(() => DictionaryPack.LoadTechnical(stream));
    }

    private static MemoryStream CreatePack(string? defect = null)
    {
        var files = new Dictionary<string, byte[]>
        {
            ["technical-en.txt"] = Encoding.UTF8.GetBytes("nullability\nasync\n"),
            ["technical-ru.txt"] = Encoding.UTF8.GetBytes("архитектура\n"),
            ["technical-protected.txt"] = Encoding.UTF8.GetBytes("async\n"),
            ["LICENSE.txt"] = Encoding.UTF8.GetBytes("MIT\n"),
            ["sources.json"] = Encoding.UTF8.GetBytes("{}\n")
        };
        if (defect == "invalidUtf8")
            files["technical-ru.txt"] = [0xFF];
        var manifest = new
        {
            formatVersion = defect == "version" ? 2 : 1,
            indexVersion = defect == "index" ? 1 : 0,
            id = "technical.general",
            version = "1.0.0",
            files = files.Select(pair => new
            {
                name = pair.Key,
                size = pair.Value.Length + (defect == "size" && pair.Key == "technical-en.txt" ? 1 : 0),
                sha256 = defect == "hash" && pair.Key == "technical-en.txt" ? new string('0', 64) :
                    Convert.ToHexString(SHA256.HashData(pair.Value))
            })
        };
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write("manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest));
            foreach (var pair in files)
                if (defect != "missing" || pair.Key != "technical-en.txt")
                    Write(pair.Key, pair.Value);
            if (defect == "duplicate")
                Write("technical-en.txt", files["technical-en.txt"]);
            if (defect == "extra")
                Write("unknown.txt", []);

            void Write(string name, byte[] content)
            {
                using var entry = archive.CreateEntry(name).Open();
                entry.Write(content);
            }
        }
        stream.Position = 0;
        return stream;
    }
}
