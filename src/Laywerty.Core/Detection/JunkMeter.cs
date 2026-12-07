using System.Globalization;
using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Detection;

public static class JunkMeter
{
    private const string RussianVowels = "аеёиоуыэюя";
    private const string EnglishVowels = "aeiouy";

    public static bool IsJunk(string word, Language language, IReadOnlySet<string> possibleBigrams)
    {
        string lowered = word.ToLowerInvariant();
        if (StringInfo.GetNextTextElementLength(lowered.AsSpan()) == lowered.Length)
            return false;

        return !ContainsVowel(lowered, language) ||
            BigramTables.Enumerate(lowered).Any(bigram => !possibleBigrams.Contains(bigram));
    }

    public static bool IsClean(string word, Language language, IReadOnlySet<string> plausibleBigrams)
    {
        string lowered = word.ToLowerInvariant();
        return ContainsVowel(lowered, language) &&
            BigramTables.Enumerate(lowered).All(bigram => plausibleBigrams.Contains(bigram));
    }

    private static bool ContainsVowel(string word, Language language)
    {
        string vowels = language == Language.Russian ? RussianVowels : EnglishVowels;
        var elements = StringInfo.GetTextElementEnumerator(word);
        while (elements.MoveNext())
        {
            string element = elements.GetTextElement();
            if (element.Length == 1 && vowels.Contains(element[0]))
                return true;
        }
        return false;
    }
}
