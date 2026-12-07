using System.Buffers.Binary;
using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Tests.Dictionaries;

public class DictionaryCacheTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), $"Laywerty-{Guid.NewGuid():N}");
    private string EnglishCache => Path.Combine(directory, "en.ssbf");
    private string RussianCache => Path.Combine(directory, "ru.ssbf");

    [Fact]
    public void ValidCacheIsReused()
    {
        Load();
        File.SetLastWriteTimeUtc(EnglishCache, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        DateTime lastWriteTime = File.GetLastWriteTimeUtc(EnglishCache);

        IWordDictionary dictionary = Load();

        Assert.Equal(lastWriteTime, File.GetLastWriteTimeUtc(EnglishCache));
        Assert.True(dictionary.Contains(Language.English, "HELLO"));
        Assert.True(dictionary.Contains(Language.Russian, "ПРИВЕТ"));
        Assert.False(dictionary.Contains(Language.English, "hello47"));
        Assert.True(dictionary.HasPrefix(Language.English, "he"));
    }

    [Theory]
    [InlineData("magic")]
    [InlineData("version")]
    [InlineData("bit count")]
    [InlineData("hash count")]
    [InlineData("storage count")]
    [InlineData("truncated")]
    [InlineData("trailing byte")]
    [InlineData("source fingerprint")]
    [InlineData("payload fingerprint")]
    [InlineData("payload")]
    [InlineData("different source payload")]
    public void CorruptCacheIsRebuilt(string corruption)
    {
        Load();
        byte[] original = File.ReadAllBytes(EnglishCache);
        byte[] damaged = (byte[])original.Clone();
        switch (corruption)
        {
            case "magic":
                damaged[0] ^= 0xff;
                break;
            case "version":
                damaged[4] ^= 0xff;
                break;
            case "bit count":
                BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(8), uint.MaxValue);
                break;
            case "hash count":
                BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(12), uint.MaxValue);
                break;
            case "storage count":
                BinaryPrimitives.WriteUInt32LittleEndian(damaged.AsSpan(16), uint.MaxValue);
                break;
            case "truncated":
                Array.Resize(ref damaged, damaged.Length - 1);
                break;
            case "trailing byte":
                Array.Resize(ref damaged, damaged.Length + 1);
                break;
            case "source fingerprint":
                damaged[20] ^= 0xff;
                break;
            case "payload fingerprint":
                damaged[52] ^= 0xff;
                break;
            case "payload":
                Array.Clear(damaged, damaged.Length - sizeof(ulong), sizeof(ulong));
                break;
            case "different source payload":
                // Оба маленьких фильтра имеют одинаковые размеры, но русский полезный нагрузка и её отпечаток
                // принадлежат другому источнику.
                File.ReadAllBytes(RussianCache).AsSpan(52).CopyTo(damaged.AsSpan(52));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(corruption));
        }
        File.WriteAllBytes(EnglishCache, damaged);

        IWordDictionary dictionary = Load();

        Assert.True(dictionary.Contains(Language.English, "hello"));
        Assert.True(dictionary.Contains(Language.Russian, "привет"));
        Assert.False(dictionary.Contains(Language.English, "hello47"));
        Assert.Equal(original, File.ReadAllBytes(EnglishCache));
    }

    [Fact]
    public void ChangedSourceInvalidatesCache()
    {
        IWordDictionary original = Load();
        byte[] originalEnglishCache = File.ReadAllBytes(EnglishCache);
        byte[] originalRussianCache = File.ReadAllBytes(RussianCache);
        File.SetLastWriteTimeUtc(RussianCache, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        DateTime russianLastWrite = File.GetLastWriteTimeUtc(RussianCache);

        // Одинаковое количество источников и длина; изменяется только содержание источника.
        IWordDictionary changed = WordDictionary.Load(
            new StringReader("world"), new StringReader("привет"), directory);

        Assert.True(changed.Contains(Language.English, "WORLD"));
        Assert.False(changed.Contains(Language.English, "hello"));
        Assert.True(changed.HasPrefix(Language.English, "wor"));
        Assert.False(changed.HasPrefix(Language.English, "hel"));
        Assert.True(original.Contains(Language.English, "hello"));
        Assert.False(original.Contains(Language.English, "world"));
        Assert.NotEqual(originalEnglishCache, File.ReadAllBytes(EnglishCache));
        Assert.Equal(originalRussianCache, File.ReadAllBytes(RussianCache));
        Assert.Equal(russianLastWrite, File.GetLastWriteTimeUtc(RussianCache));
    }

    [Fact]
    public void UnusableCacheDirectoryDoesNotPreventLoading()
    {
        Directory.CreateDirectory(directory);
        string blockedDirectory = Path.Combine(directory, "file");
        File.WriteAllText(blockedDirectory, "not a directory");

        IWordDictionary dictionary = WordDictionary.Load(
            new StringReader("hello"), new StringReader("привет"), blockedDirectory);

        Assert.True(dictionary.Contains(Language.English, "hello"));
        Assert.True(dictionary.Contains(Language.Russian, "привет"));
        Assert.False(dictionary.Contains(Language.English, "hellox"));
    }

    private IWordDictionary Load() =>
        WordDictionary.Load(new StringReader("hello"), new StringReader("привет"), directory);

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
