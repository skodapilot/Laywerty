using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Personalization;

/// <summary>Принимает консервативное решение об исправлении одного завершённого слова.</summary>
public sealed class TypoCorrector(ITypoLexicon lexicon, IWordDictionary dictionary)
{
    private const int MaxWordLength = 64;
    private const int MaxTrailingPunctuation = 3;
    private const int EditDistance = 1;

    public bool IsAvailable(Language language) => lexicon.IsAvailable(language);

    public string? Correct(string word, Language language, ExceptionsService exceptions, bool yoficatorEnabled)
    {
        if (!lexicon.IsAvailable(language) || word.Length > MaxWordLength + MaxTrailingPunctuation ||
            CodeTokenPolicy.IsProtected(word, null))
            return null;

        string core = word.TrimEnd('.', ',', '!', '?', ':', ';');
        if (core.Length is < 3 or > MaxWordLength || word.Length - core.Length > MaxTrailingPunctuation ||
            !core.All(character => SpellingEvidence.IsLanguageLetter(character, language)) ||
            exceptions.IsWordExcepted(word) || exceptions.IsWordExcepted(core))
            return null;

        string lower = core.ToLowerInvariant();
        if (core != lower && core != Capitalize(lower))
            return null;
        if (dictionary.Contains(language, lower) || lexicon.IsKnown(language, core) ||
            lexicon.IsKnown(language, lower) || lexicon.IsKnown(language, Capitalize(lower)))
            return null;

        var candidates = lexicon.FindClosest(language, lower, EditDistance)
            .Where(candidate => candidate.Distance == EditDistance && candidate.Frequency > 0 &&
                candidate.Word != lower && candidate.Word.All(c => SpellingEvidence.IsLanguageLetter(c, language)) &&
                candidate.Word == candidate.Word.ToLowerInvariant() && lexicon.IsSuggestionAllowed(language, candidate.Word))
            .OrderByDescending(candidate => candidate.Frequency)
            .Take(2)
            .ToArray();

        if (candidates.Length == 0)
            return null;
        if (candidates.Length == 2 &&
            candidates[0].Frequency / (double)candidates[1].Frequency < (core.Length == 3 ? 10 : 4))
            return null;

        string replacement = candidates[0].Word;
        // Не менять первую букву слова с заглавной: это может быть имя собственное.
        if (char.IsUpper(core[0]) && lower[0] != replacement[0])
            return null;
        if (language == Language.Russian &&
            lower.Replace('ё', 'е') == replacement.Replace('ё', 'е') &&
            (!yoficatorEnabled || lower.Contains('ё')))
            return null;

        return (char.IsUpper(core[0]) ? Capitalize(replacement) : replacement) + word[core.Length..];
    }

    private static string Capitalize(string word) => char.ToUpperInvariant(word[0]) + word[1..];
}
