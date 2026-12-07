using WeCantSpell.Hunspell;

namespace Laywerty.Core.Personalization;

/// <summary>Локальные неизменяемые после загрузки словари для проверки слов и поиска опечаток.</summary>
public sealed class HunspellSymSpellLexicon : ITypoLexicon
{
    private const long MaximumDictionaryBytes = 16 * 1024 * 1024;
    private const int MaximumEditDistance = 1;
    private readonly LanguageIndex? russian;
    private readonly LanguageIndex? english;

    private HunspellSymSpellLexicon(LanguageIndex? russian, LanguageIndex? english)
    {
        this.russian = russian;
        this.english = english;
    }

    public static ITypoLexicon Load(string directory, Action<string>? validateFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return new HunspellSymSpellLexicon(
            LoadIndex(directory, "ru-100k.txt", ["ru_RU"], validateFile),
            LoadIndex(directory, "en-80k.txt", ["en_US", "en_GB"], validateFile));
    }

    public bool IsAvailable(Language language) => GetIndex(language) is not null;

    public bool IsKnown(Language language, string word) =>
        GetIndex(language)?.Dictionaries.Any(dictionary => dictionary.Check(word)) == true;

    public bool IsSuggestionAllowed(Language language, string word)
    {
        if (GetIndex(language) is not { } index)
            return false;

        bool known = false;
        foreach (WordList dictionary in index.Dictionaries)
        {
            var result = dictionary.CheckDetails(word);
            if (!result.Correct)
                continue;
            known = true;
            var noSuggest = dictionary.Affix.NoSuggest;
            if (!noSuggest.HasValue)
                continue;

            // Запрет в любом из словарей имеет приоритет. Сложные слова
            // без проверяемого набора корней не предлагаются автоматически.
            if (result.Info.HasFlag(SpellCheckResultType.Compound))
                return false;
            string root = string.IsNullOrEmpty(result.Root) ? word : result.Root;
            var entries = dictionary[root];
            if (entries.Length == 0 || entries.Any(entry => entry.ContainsFlag(noSuggest)) ||
                (root != word && dictionary.Affix.ContClasses.Contains(noSuggest)))
                return false;
        }
        return known;
    }

    public IReadOnlyList<TypoCandidate> FindClosest(Language language, string word, int maxEditDistance)
    {
        if (GetIndex(language) is not { } index || maxEditDistance is < 0 or > MaximumEditDistance)
            return [];

        return index.Frequencies.Lookup(word, SymSpell.Verbosity.Closest, maxEditDistance)
            .Select(candidate => new TypoCandidate(candidate.term, candidate.distance, candidate.count))
            .ToArray();
    }

    private LanguageIndex? GetIndex(Language language) => language switch
    {
        Language.Russian => russian,
        Language.English => english,
        _ => null
    };

    private static LanguageIndex? LoadIndex(string directory, string frequencyFile, string[] dictionaryNames,
        Action<string>? validateFile)
    {
        try
        {
            string frequenciesPath = Path.Combine(directory, frequencyFile);
            if (!IsUsableFile(frequenciesPath, validateFile) || dictionaryNames.Any(name =>
                    !IsUsableFile(Path.Combine(directory, name + ".dic"), validateFile) ||
                    !IsUsableFile(Path.Combine(directory, name + ".aff"), validateFile)))
                return null;

            WordList[] dictionaries = dictionaryNames
                .Select(name => WordList.CreateFromFiles(Path.Combine(directory, name + ".dic")))
                .ToArray();
            if (dictionaries.Any(dictionary => dictionary.RootCount == 0))
                return null;

            var frequencies = new SymSpell(initialCapacity: 100_000, maxDictionaryEditDistance: MaximumEditDistance);
            return frequencies.LoadDictionary(frequenciesPath, 0, 1) && frequencies.WordCount > 0
                ? new LanguageIndex(dictionaries, frequencies)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                   or FormatException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool IsUsableFile(string path, Action<string>? validateFile)
    {
        validateFile?.Invoke(path);
        var file = new FileInfo(path);
        return file.Exists && file.Length is > 0 and <= MaximumDictionaryBytes;
    }

    private sealed record LanguageIndex(WordList[] Dictionaries, SymSpell Frequencies);
}
