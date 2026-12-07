using System.Diagnostics;
using System.Security.Cryptography;
using Laywerty.Core.Dictionaries;
using Xunit.Abstractions;

namespace Laywerty.Core.Tests.Dictionaries;

public class PinnedCorpusTests(ITestOutputHelper output)
{
    internal const string ResourceDirectoryVariable = "LAYWERTY_DICTIONARY_DIRECTORY";

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void PinnedCorporaMatchExactMembershipAfterCacheRoundTrip()
    {
        string directory = Environment.GetEnvironmentVariable(ResourceDirectoryVariable)!;
        string english = Path.Combine(directory, "en_US.txt");
        string russian = Path.Combine(directory, "ru_RU.txt");
        VerifyHash(english, "7F11C501252C1C077FBE49A97414142F459B3668617878FDE8FD19FFADFCF9BF");
        VerifyHash(russian, "DFA32A50A6A3D93CBEDDF4E279614D616D4ECFE0F82562A751D24F0D952885F6");

        string cacheDirectory = Path.Combine(Path.GetTempPath(), $"Laywerty-Corpus-{Guid.NewGuid():N}");
        try
        {
            VerifyLoad(english, russian, cacheDirectory, "Cold (no Bloom cache)");
            string englishCache = Path.Combine(cacheDirectory, "en.ssbf");
            File.SetLastWriteTimeUtc(englishCache, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            DateTime lastWriteTime = File.GetLastWriteTimeUtc(englishCache);
            VerifyLoad(english, russian, cacheDirectory, "Warm (existing Bloom cache)");
            Assert.Equal(lastWriteTime, File.GetLastWriteTimeUtc(englishCache));
        }
        finally
        {
            if (Directory.Exists(cacheDirectory))
            {
                Directory.Delete(cacheDirectory, recursive: true);
            }
        }
    }

    [PinnedCorpusFact]
    [Trait("Category", "PinnedCorpus")]
    public void PinnedBasePackPreservesExactMembershipAndPrefixes()
    {
        string directory = Environment.GetEnvironmentVariable(ResourceDirectoryVariable)!;
        using var stream = File.OpenRead(Path.Combine(directory, DictionaryPack.BaseFileName));
        var stopwatch = Stopwatch.StartNew();
        var dictionary = DictionaryPack.LoadBase(stream);
        stopwatch.Stop();
        output.WriteLine($"Base pack load: {stopwatch.Elapsed.TotalMilliseconds:F1} ms.");
        VerifyWords(dictionary, Language.English, Path.Combine(directory, "en_US.txt"), 357599);
        VerifyWords(dictionary, Language.Russian, Path.Combine(directory, "ru_RU.txt"), 339053);
    }

    private void VerifyLoad(string english, string russian, string cacheDirectory, string scenario)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        long initialWorkingSet = process.WorkingSet64;

        var stopwatch = Stopwatch.StartNew();
        IWordDictionary dictionary;
        using (var englishReader = File.OpenText(english))
        using (var russianReader = File.OpenText(russian))
        {
            dictionary = WordDictionary.Load(englishReader, russianReader, cacheDirectory);
        }
        stopwatch.Stop();
        process.Refresh();
        output.WriteLine($"{scenario}: {stopwatch.Elapsed.TotalMilliseconds:F1} ms; " +
            $"working set {initialWorkingSet / 1048576.0:F1} -> {process.WorkingSet64 / 1048576.0:F1} MiB.");

        VerifyWords(dictionary, Language.English, english, 357599);
        VerifyWords(dictionary, Language.Russian, russian, 339053);
        foreach (string word in new[] { "jgnbvbpbhjdfyyhj", "ghjghwb", "erfposdf" })
        {
            Assert.False(dictionary.Contains(Language.English, word), word);
        }
    }

    private void VerifyWords(IWordDictionary dictionary, Language language, string path, int expectedLineCount)
    {
        int lineCount = 0;
        int eligibleCount = 0;
        foreach (string line in File.ReadLines(path))
        {
            lineCount++;
            string word = line.Trim().ToLowerInvariant();
            Assert.Equal(line, word);
            if (word.Length < 2)
            {
                Assert.False(dictionary.Contains(language, word), word);
                continue;
            }
            eligibleCount++;
            Assert.True(dictionary.Contains(language, word), word);
            Assert.True(dictionary.HasPrefix(language, word), word);
            // Закрепленные списки не содержат символ '#', поэтому это гарантированно нечлен, даже если это
            // ложноположительное значение Блума.
            Assert.False(dictionary.Contains(language, word + "#"), word);
        }
        Assert.Equal(expectedLineCount, lineCount);
        output.WriteLine($"{language}: verified {eligibleCount} normalized members and nonmember probes ({lineCount} source lines).");
    }

    private static void VerifyHash(string path, string expected)
    {
        using var stream = File.OpenRead(path);
        Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(stream)));
    }
}

public sealed class PinnedCorpusFactAttribute : FactAttribute
{
    public PinnedCorpusFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(PinnedCorpusTests.ResourceDirectoryVariable)))
        {
            Skip = $"Set {PinnedCorpusTests.ResourceDirectoryVariable} to the pinned dictionary directory.";
        }
    }
}
