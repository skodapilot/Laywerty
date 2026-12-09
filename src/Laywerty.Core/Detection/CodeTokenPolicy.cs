using System.Text;
using System.Text.RegularExpressions;
using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Detection;

/// <summary>Распознает структурированные токены в явно предоставленном тексте.</summary>
public static class CodeTokenPolicy
{
    private static readonly Regex StructuredToken = new(
        @"(?:_|[\p{L}]\d|\d[\p{L}]|[\p{L}\d]\.[\p{L}\d]|::|[\\/]|@|^--|[\p{Ll}\d]\p{Lu})",
        RegexOptions.CultureInvariant);

    public static bool IsProtected(string text, TechnicalVocabulary? vocabulary)
    {
        if (LanguageDetector.ShouldSkip(text) || vocabulary?.IsProtected(text) == true)
            return true;

        if (LanguageDetector.Core(text) is { } core &&
            (CommonAbbreviations.Contains(core) || vocabulary?.IsProtected(core) == true ||
             (LanguageDetector.TextLength(core) >= 2 &&
              core.EnumerateRunes().Where(Rune.IsLetter).All(Rune.IsUpper))))
            return true;

        // Игнорировать пунктуацию окружающего текста только для структурной классификации.
        string token = text.Trim(' ', '\t', '(', ')', '[', ']', '{', '}', '"', '\'', ',', '.', '!', '?', ';');
        return vocabulary?.IsProtected(token) == true ||
            LanguageDetector.ShouldSkip(token) || StructuredToken.IsMatch(token);
    }
}
