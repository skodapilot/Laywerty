using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Detection;

/// <summary>Причины наблюдаемости для немедленной оценки или подавления со стороны вызывающей
/// стороны.</summary>
public enum InstantSilenceReason
{
    ShouldSkip,
    JunkGate,
    OwnIsWord,
    MixedScript,
    CandidateNotValidated,
    BelowFloor,
    BelowMargin,
    AlreadyCorrected,
    AmbiguousKeyRecent,
    TooLong,
    HeldKeys
}

/// <summary>Оценивает исправление в середине слова без изменения контекста оценки границы.</summary>
public sealed class InstantCorrectionAnalyzer(IWordDictionary dictionary)
{
    public const int MinLength = DetectionThresholds.LegacyMinimumInstantLength;
    public const int MaxLength = DetectionThresholds.LegacyMaximumInstantLength;
    private const int CurrentCeiling = 5;

    public DetectionResult Evaluate(DetectionRequest request)
    {
        var current = request.Current;
        var alternative = request.Alternative;

        DetectionResult Keep(InstantSilenceReason? reason = null) =>
            new(false, current.Language, current.Text)
            {
                ContextLanguage = request.PreviousLanguage,
                SilenceReason = reason
            };

        DetectionResult Switch(bool learned = false) =>
            new(true, alternative.Language, alternative.Text)
            {
                ContextLanguage = request.PreviousLanguage,
                WasLearned = learned
            };

        if (!Enum.IsDefined(request.Region) ||
            (request.Mode != CorrectionMode.Inherit &&
             (request.Mode != CorrectionMode.Contextual || request.Region != TextRegion.Prose)))
            return Keep();

        var thresholds = DetectionThresholds.Resolve(request);
        int keyCount = request.BufferedKeyCount ?? LanguageDetector.TextLength(current.Text);
        if (keyCount < thresholds.MinimumInstantLength)
            return Keep();
        if (keyCount > thresholds.MaximumInstantLength)
            return Keep(InstantSilenceReason.TooLong);
        if (current.Text.Length == 0 || LanguageDetector.ShouldSkip(current.Text) || !Enum.IsDefined(current.Language))
            return Keep(InstantSilenceReason.ShouldSkip);

        bool hasAlternative = LanguageDetector.HasOtherLayout(request);
        var own = CombinedScore(current);
        // Точное техническое название надёжнее биграмм, но не известного слова или префикса
        // в текущей раскладке.
        if (hasAlternative && IsExactTechnicalReading(alternative))
        {
            if (own.WordLevel > 0 ||
                LanguageDetector.LearnedHitApplies(current.Text, current.Language, request.LearnedWords))
                return Keep(InstantSilenceReason.OwnIsWord);
            return Switch();
        }

        // Механизм A обходит пороги мусора и оценку, но
        // никогда не подтверждённое слово или префикс на текущей стороне.
        if (hasAlternative && request.InstantLearnedWords?.TryGetValue(alternative.Language, out var active) == true &&
            active.Count > 0 && own.WordLevel == 0 &&
            alternative.Text.Length > 0 && !LanguageDetector.IsMixedScript(alternative.Text) &&
            active.Contains(alternative.Text.ToLowerInvariant()))
            return Switch(learned: true);

        // Допустимые биграммы сами по себе не доказывают правильность исходного чтения.
        // Разрешаем точное словарное совпадение другой раскладки, если у исходного чтения
        // нет ни словарного, ни положительного языкового подтверждения.
        if (JunkMeter.IsClean(current.Text, current.Language, dictionary.GetPlausibleBigrams(current.Language)) &&
            (!hasAlternative || own.WordLevel > 0 || own.Total > 0 ||
             !dictionary.Contains(alternative.Language, alternative.Text)))
            return Keep(InstantSilenceReason.JunkGate);

        if (own.WordLevel > 0 || own.Total > CurrentCeiling)
            return Keep(InstantSilenceReason.OwnIsWord);

        // Отредактированный запрос представляет ровно две активные раскладки, поэтому
        // существует не более одного кандидата для проверки и ранжирования.
        if (!hasAlternative)
            return Keep(InstantSilenceReason.CandidateNotValidated);
        if (alternative.Text.Length == 0 || LanguageDetector.IsMixedScript(alternative.Text))
            return Keep(InstantSilenceReason.MixedScript);

        var candidate = CombinedScore(alternative);
        if (candidate.WordLevel == 0)
            return Keep(InstantSilenceReason.CandidateNotValidated);
        if (candidate.Total < thresholds.InstantFloor)
            return Keep(InstantSilenceReason.BelowFloor);
        if (candidate.Total - own.Total < thresholds.InstantMargin)
            return Keep(InstantSilenceReason.BelowMargin);

        return Switch();
    }

    private bool IsExactTechnicalReading(LayoutCandidate candidate) =>
        CommonAbbreviations.Contains(candidate.Language, candidate.Text) ||
        (candidate.Language == Language.English &&
            candidate.Text.Equals("github", StringComparison.OrdinalIgnoreCase) &&
            dictionary.Contains(Language.English, "github"));

    private (int Total, int WordLevel) CombinedScore(LayoutCandidate reading)
    {
        string lowered = reading.Text.ToLowerInvariant();
        int length = LanguageDetector.TextLength(lowered);
        if (length < 2)
            return (0, 0);

        if (CommonAbbreviations.Contains(reading.Language, lowered))
        {
            int abbreviationScore = 80 + Math.Min(20, length * 2);
            return (abbreviationScore, abbreviationScore);
        }

        // Только точное соответствие и доказательства в памяти префикса. В отличие от
        // оценки границы, мгновенная оценка не выделяет знаки препинания,
        // использует закрытые списки коротких слов или добавляет контекстные/раскладочные предпочтения.
        int wordLevel = 0;
        if (dictionary.Contains(reading.Language, lowered))
            wordLevel = 80 + Math.Min(20, length * 2);
        else if (dictionary.HasPrefix(reading.Language, lowered))
            wordLevel = 35;

        return (wordLevel + NGramAnalyzer.Score(lowered, reading.Language) +
            WordFrequency.Bonus(lowered, reading.Language), wordLevel);
    }
}
