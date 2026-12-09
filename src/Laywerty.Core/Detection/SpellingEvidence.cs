namespace Laywerty.Core.Detection;

public enum SpellingReading
{
    Unavailable,
    KnownWord,
    PlausibleMisspelling,
    Unknown
}

/// <summary>Только для чтения: доказательства двух явно предоставленных завершённых слов.</summary>
public sealed record SpellingEvidence(SpellingReading Current, SpellingReading Alternative)
{
    public bool IsComplete =>
        Current != SpellingReading.Unavailable && Enum.IsDefined(Current) &&
        Alternative != SpellingReading.Unavailable && Enum.IsDefined(Alternative);

    public const int MaximumWordLength = 64;

    /// <summary>
    /// Ограничить доказательства до неоднозначных пар слов в прозе. Общий буквенный
    /// знак препинания разрешён; конкурирующее разобранное чтение — нет.
    /// Это тестирует предоставленные метаданные; хосты должны убедиться, что их
    /// подготовленные ресурсы защиты доступны до отправки провайдера.
    /// </summary>
    public static bool TryGetWords(DetectionRequest request, out string current, out string alternative)
    {
        current = alternative = "";
        if (request.Region != TextRegion.Prose || request.IsTerminal ||
            request.Mode is not (CorrectionMode.Inherit or CorrectionMode.Contextual or CorrectionMode.Conservative) ||
            !LanguageDetector.HasOtherLayout(request) ||
            !TryGetWord(request.Current, out current) || !TryGetWord(request.Alternative, out alternative) ||
            current.Length != alternative.Length ||
            !request.Current.Text.AsSpan(current.Length).SequenceEqual(request.Alternative.Text.AsSpan(alternative.Length)))
            return false;

        return !CodeTokenPolicy.IsProtected(request.Current.Text, request.TechnicalVocabulary) &&
            !CodeTokenPolicy.IsProtected(request.Alternative.Text, request.TechnicalVocabulary);
    }

    private static bool TryGetWord(LayoutCandidate reading, out string word)
    {
        word = "";
        if (reading.Text.Length is < 4 or > MaximumWordLength + 3)
            return false;

        word = reading.Text.TrimEnd('.', ',', '!', '?');
        return word.Length is >= 4 and <= MaximumWordLength &&
            reading.Text.Length - word.Length <= 3 &&
            word.All(character => IsLanguageLetter(character, reading.Language)) &&
            (reading.TextWithoutTrailingKeys is null || reading.TextWithoutTrailingKeys == word);
    }

    public static bool IsLanguageLetter(char character, Language language) => language switch
    {
        Language.English => character is >= 'a' and <= 'z' or >= 'A' and <= 'Z',
        Language.Russian => character is >= 'а' and <= 'я' or >= 'А' and <= 'Я' or 'ё' or 'Ё',
        _ => false
    };
}
