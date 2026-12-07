using System.Globalization;
using System.Text;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Personalization;

public static class SmartCaseNormalizer
{
    public static string? Normalize(string word, bool capitalizeSentenceStart)
    {
        if (!IsLetterWord(word) || CommonAbbreviations.Contains(word))
            return null;

        int firstLength = StringInfo.GetNextTextElementLength(word.AsSpan());
        string rest = word[firstLength..];
        if (capitalizeSentenceStart && rest == rest.ToLowerInvariant())
        {
            string replacement = word[..firstLength].ToUpperInvariant() + rest;
            if (replacement != word)
                return replacement;
        }

        return LateShiftNormalize(word);
    }

    public static string? LateShiftNormalize(string word)
    {
        if (!IsLetterWord(word) || CommonAbbreviations.Contains(word))
            return null;

        int[] characters = StringInfo.ParseCombiningCharacters(word);
        if (characters.Length < 3)
            return null;

        string firstTwo = word[..characters[2]];
        string remainder = word[characters[2]..];
        if (firstTwo != firstTwo.ToUpperInvariant() || remainder != remainder.ToLowerInvariant())
            return null;

        string replacement = word[..characters[1]] + word[characters[1]..].ToLowerInvariant();
        return replacement == word ? null : replacement;
    }

    private static bool IsLetterWord(string word) =>
        word.Length > 0 && SwitcherSettings.IsWellFormedText(word) && word.EnumerateRunes().All(Rune.IsLetter);
}
