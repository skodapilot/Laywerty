using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Tests.Dictionaries;

public class DictionaryPackTests
{
    [Fact]
    public void LoadsBaseWordsAndPrefixes()
    {
        using var stream = CreatePack();
        var dictionary = DictionaryPack.LoadBase(stream);

        Assert.True(dictionary.Contains(Language.Russian, "привет"));
        Assert.True(dictionary.Contains(Language.English, "hello"));
        Assert.True(dictionary.HasPrefix(Language.English, "hell"));
        Assert.False(dictionary.Contains(Language.English, "hell"));
        Assert.False(dictionary.Contains(Language.Russian, "hello"));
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

        Assert.Throws<InvalidDataException>(() => DictionaryPack.LoadBase(stream));
    }

    private static MemoryStream CreatePack(string? defect = null)
    {
        var files = new Dictionary<string, byte[]>
        {
            ["en_US.txt"] = Encoding.UTF8.GetBytes("hello\nworld\n"),
            ["ru_RU.txt"] = Encoding.UTF8.GetBytes("привет\nмир\n"),
            ["LICENSE.txt"] = Encoding.UTF8.GetBytes("MIT\n"),
            ["sources.json"] = Encoding.UTF8.GetBytes("{}\n")
        };
        if (defect == "invalidUtf8")
            files["ru_RU.txt"] = [0xFF];
        var manifest = new
        {
            formatVersion = defect == "version" ? 2 : 1,
            indexVersion = defect == "index" ? 1 : 0,
            id = "language.base",
            version = "1.0.0",
            files = files.Select(pair => new
            {
                name = pair.Key,
                size = pair.Value.Length + (defect == "size" && pair.Key == "en_US.txt" ? 1 : 0),
                sha256 = defect == "hash" && pair.Key == "en_US.txt" ? new string('0', 64) :
                    Convert.ToHexString(SHA256.HashData(pair.Value))
            })
        };
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write("manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest));
            foreach (var pair in files)
                if (defect != "missing" || pair.Key != "en_US.txt")
                    Write(pair.Key, pair.Value);
            if (defect == "duplicate")
                Write("en_US.txt", files["en_US.txt"]);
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
