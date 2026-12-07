using System.Collections.Frozen;
using System.Globalization;

namespace Laywerty.Core.Dictionaries;

public sealed class WordDictionary : IWordDictionary
{
    private readonly WordIndex english;
    private readonly WordIndex russian;
    private readonly FrozenDictionary<string, string> yoReplacements;

    private WordDictionary(WordIndex english, WordIndex russian)
    {
        this.english = english;
        this.russian = russian;
        yoReplacements = russian.BuildYoReplacements();
    }

    public static IWordDictionary Load(TextReader english, TextReader russian, string? cacheDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(english);
        ArgumentNullException.ThrowIfNull(russian);

        return new WordDictionary(
            LoadIndex(english, cacheDirectory, "en.ssbf"),
            LoadIndex(russian, cacheDirectory, "ru.ssbf"));
    }

    public bool Contains(Language language, string word) =>
        !string.IsNullOrEmpty(word) && GetIndex(language)?.Contains(word.ToLowerInvariant()) == true;

    public bool HasPrefix(Language language, string prefix) =>
        !string.IsNullOrEmpty(prefix) && GetIndex(language)?.HasPrefix(prefix.ToLowerInvariant()) == true;

    public string? FindYoReplacement(string word) =>
        yoReplacements.GetValueOrDefault(word.ToLowerInvariant());

    public IReadOnlySet<string> GetPossibleBigrams(Language language) =>
        GetIndex(language)?.Bigrams.Possible ?? FrozenSet<string>.Empty;

    public IReadOnlySet<string> GetPlausibleBigrams(Language language) =>
        GetIndex(language)?.Bigrams.Plausible ?? FrozenSet<string>.Empty;

    private WordIndex? GetIndex(Language language) => language switch
    {
        Language.English => english,
        Language.Russian => russian,
        _ => null
    };

    private static WordIndex LoadIndex(TextReader reader, string? cacheDirectory, string cacheFileName)
    {
        var words = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            string word = line.Trim().ToLowerInvariant();
            // Входящие подсчитывают графемные кластеры, а не кодовые единицы UTF-16.
            if (word.Length >= 2 && StringInfo.GetNextTextElementLength(word.AsSpan()) < word.Length)
            {
                words.Add(word);
            }
        }

        words.Sort(StringComparer.Ordinal);
        string[] sortedWords = words.ToArray();
        BloomFilter bloom = DictionaryCache.GetOrBuild(sortedWords, cacheDirectory, cacheFileName);
        return new WordIndex(sortedWords, bloom, BigramTables.Build(sortedWords));
    }

    private sealed class WordIndex(string[] words, BloomFilter bloom, BigramTables bigrams)
    {
        public BigramTables Bigrams { get; } = bigrams;

        public FrozenDictionary<string, string> BuildYoReplacements()
        {
            var replacements = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (string word in words)
            {
                if (!word.Contains('ё') || !word.All(c => c is >= 'а' and <= 'я' or 'ё'))
                    continue;

                string key = word.Replace('ё', 'е');
                // Словарь содержит и написания без ё, и самостоятельные слова с е.
                // Без контекста нельзя безопасно различить их, если оба варианта известны.
                if (Contains(key))
                    continue;

                if (!replacements.TryAdd(key, word) && replacements[key] != word)
                    replacements[key] = null;
            }

            return replacements.Where(pair => pair.Value is not null)
                .ToFrozenDictionary(pair => pair.Key, pair => pair.Value!, StringComparer.Ordinal);
        }

        public bool Contains(string word) =>
            bloom.MayContain(word) && Array.BinarySearch(words, word, StringComparer.Ordinal) >= 0;

        public bool HasPrefix(string prefix)
        {
            int index = Array.BinarySearch(words, prefix, StringComparer.Ordinal);
            if (index >= 0)
            {
                return true;
            }

            // BinarySearch возвращает дополнение точки вставки.
            index = ~index;
            return index < words.Length && words[index].StartsWith(prefix, StringComparison.Ordinal);
        }
    }
}
