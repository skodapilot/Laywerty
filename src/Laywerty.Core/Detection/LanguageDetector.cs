using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Detection;

public sealed class LanguageDetector(IWordDictionary dictionary)
{
    private const int ContextBias = 5;
    private const int CurrentLayoutTieBreaker = 5;

    private static readonly Regex[] SkipPatterns =
    [
        new(@"^\d+$", RegexOptions.CultureInvariant),
        new(@"^0x[0-9a-fA-F]+$", RegexOptions.CultureInvariant),
        new(@"^[a-zA-Z_]\w*[A-Z]\w*$", RegexOptions.CultureInvariant),
        new(@"^[a-zA-Z_]+_[a-zA-Z_]+$", RegexOptions.CultureInvariant),
        new(@"^https?://", RegexOptions.CultureInvariant),
        new(@"^[\w.]+@[\w.]+", RegexOptions.CultureInvariant),
        new(@"^[/~][\w/.]+", RegexOptions.CultureInvariant),
        new(@"^\.[a-z]+", RegexOptions.CultureInvariant),
        new(@"^[A-Z]{2,}$", RegexOptions.CultureInvariant)
    ];

    private static readonly Regex LateShiftPattern = new(@"^[A-Z]{2}[a-z]+$", RegexOptions.CultureInvariant);

    // Записи из одной и двух букв во встроенных словарях слишком многочисленны для однозначной оценки
    // коротких токенов. Используем закрытые списки оригинального проекта.
    private static readonly HashSet<string> OneLetterRussian = ["а", "и", "в", "к", "о", "с", "у", "я"];
    private static readonly HashSet<string> OneLetterEnglish = ["a", "i"];
    private static readonly HashSet<string> TwoLetterRussian =
    [
        "на", "не", "но", "он", "мы", "за", "по", "от", "до", "из", "их", "им", "ей", "ты", "вы",
        "да", "же", "ли", "бы", "то", "ни", "ну", "со", "во", "ко", "об", "ой", "ах", "ох", "эй", "ща", "ру"
    ];
    private static readonly HashSet<string> TwoLetterEnglish =
    [
        "am", "an", "as", "at", "be", "by", "do", "go", "he", "hi", "id", "if", "in", "is", "it",
        "me", "my", "no", "of", "oh", "ok", "on", "or", "so", "to", "up", "us", "we", "ex", "re"
    ];

    private static readonly Dictionary<string, string> ConflictPairs = new(StringComparer.Ordinal)
    {
        ["мы"] = "vs",
        ["ли"] = "kb",
        ["во"] = "dj",
        ["ща"] = "of"
    };

    private sealed record Projection(string Core, string Replacement);
    private sealed record Candidate(Language Language, Projection Reading, int Score, bool InDictionary);

    public DetectionResult Detect(DetectionRequest request)
    {
        if (!Enum.IsDefined(request.Region))
            return Keep(request, request.PreviousLanguage);

        var baseline = request.Mode switch
        {
            CorrectionMode.Inherit => Detect(request, protectCurrent: true),
            CorrectionMode.Contextual when request.Region == TextRegion.Prose => Detect(request, protectCurrent: true),
            CorrectionMode.Conservative => DetectConservative(request),
            _ => Keep(request, request.PreviousLanguage)
        };

        if (request.SpellingEvidence is not { IsComplete: true } evidence ||
            !SpellingEvidence.TryGetWords(request, out string ownWord, out _))
            return baseline;

        if (evidence.Current == SpellingReading.KnownWord)
            return baseline.ShouldSwitch ? Keep(request, request.Current.Language) : baseline;

        // Опечатки измеряются отдельно: одной близости недостаточно для переключения. Только точное
        // распознавание целевого слова добавляет словарное совпадение.
        if (baseline.ShouldSwitch || evidence.Current != SpellingReading.Unknown ||
            evidence.Alternative != SpellingReading.KnownWord ||
            ScoreWord(ownWord, request.Current.Language, request.TechnicalVocabulary) > 0 ||
            LearnedHitApplies(ownWord, request.Current.Language, request.LearnedWords))
            return baseline;

        return request.Mode == CorrectionMode.Conservative
            ? DetectConservative(request, spellingTargetKnown: true)
            : Detect(request, protectCurrent: true, spellingTargetKnown: true);
    }

    private DetectionResult DetectConservative(DetectionRequest request, bool spellingTargetKnown = false)
    {
        string current = request.Current.Text;
        var vocabulary = request.TechnicalVocabulary;
        if (!HasOtherLayout(request) || !current.EnumerateRunes().Any(Rune.IsLetter) ||
            IsMixedScript(current) || CodeTokenPolicy.IsProtected(current, vocabulary))
            return Keep(request, request.PreviousLanguage);

        var own = Projections(request.Current, current, request.AllowInferredTrailingKeyPeeling);
        if (own.Any(reading => ScoreWord(reading.Core, request.Current.Language, vocabulary) > 0 ||
            LearnedHitApplies(reading.Core, request.Current.Language, request.LearnedWords)))
            return Keep(request, request.PreviousLanguage);

        // Учитываем каждую точно совпавшую буквенную часть целевого варианта до проверки минимальной длины.
        // Даже короткое точное совпадение может сделать более длинное неоднозначным.
        var target = Projections(request.Alternative, current, request.AllowInferredTrailingKeyPeeling)
            .Where(reading => !IsMixedScript(reading.Core) &&
                (spellingTargetKnown || ScoreWord(reading.Core, request.Alternative.Language, vocabulary) > 0))
            .ToArray();
        if (target.Length == 0 || target.Any(reading => reading.Core != target[0].Core) ||
            target[0].Core.EnumerateRunes().Count(Rune.IsLetter) < DetectionThresholds.LegacyMinimumBoundaryLength)
            return Keep(request, request.PreviousLanguage);

        // Вариант без завершающих символов, если доступен, находится последним и сохраняет буквальный
        // суффикс.
        return Switch(request.Alternative.Language, target[^1]);
    }

    private DetectionResult Detect(DetectionRequest request, bool protectCurrent, bool spellingTargetKnown = false)
    {
        var current = request.Current;
        var alternative = request.Alternative;
        Language? previous = request.PreviousLanguage;
        if (!HasOtherLayout(request) || ShouldSkip(current.Text))
            return Keep(request, previous);

        var thresholds = protectCurrent ? DetectionThresholds.Resolve(request) : DetectionThresholds.LegacyFor(current.Language);
        string? ownCore = Core(current.Text);
        if (ownCore != null && IsMixedScript(ownCore))
            ownCore = null;

        // Как и правило пропуска, защита сохраняет текущий токен, не считая его свидетельством
        // предшествующего естественно-языкового контекста.
        if (protectCurrent && request.TechnicalVocabulary is { } vocabulary &&
            (vocabulary.IsProtected(current.Text) || (ownCore != null && vocabulary.IsProtected(ownCore))))
            return Keep(request, previous);

        var ownReadings = Projections(current, current.Text, request.AllowInferredTrailingKeyPeeling);
        var targetReadings = Projections(alternative, current.Text, request.AllowInferredTrailingKeyPeeling);
        Candidate? incumbent = ScoreCandidate(current.Language, ownReadings, request);
        Candidate? target = ScoreCandidate(alternative.Language, targetReadings, request, spellingTargetKnown);

        if (incumbent == null && target == null)
        {
            // Точка A: ни одна раскладка не получила оценки. Предпочитаем отображение с отделённой
            // пунктуацией, чтобы исправление внесловарного слова (OOV) не поглотило знаки препинания.
            foreach (var reading in targetReadings.AsEnumerable().Reverse())
                if (JunkOverrideFires(ownCore, reading.Core, request, thresholds))
                    return Switch(alternative.Language, reading);

            return Keep(request, current.Language);
        }

        // Сортировка Swift при равных оценках сохраняет порядок активных раскладок.
        if (target == null || (incumbent != null &&
            (incumbent.Score > target.Score || (incumbent.Score == target.Score && !request.AlternativeFirst))))
            return Keep(request, current.Language);

        Language targetLanguage = target.Language;
        if (!target.InDictionary)
        {
            // Точка C: победил кандидат, оценённый только по n-граммам. Доверять ему можно только при
            // переопределении решения; после неудачи первого варианта можно проверить другой.
            if (JunkOverrideFires(ownCore, target.Reading.Core, request, thresholds))
                return Switch(targetLanguage, target.Reading);

            var otherReading = targetReadings.FirstOrDefault(reading =>
                reading.Core != target.Reading.Core && !IsMixedScript(reading.Core));
            if (otherReading != null && JunkOverrideFires(ownCore, otherReading.Core, request, thresholds))
                return Switch(targetLanguage, otherReading);

            return Keep(request, targetLanguage);
        }

        string targetCore = target.Reading.Core.ToLowerInvariant();
        if (targetLanguage == Language.Russian &&
            ConflictPairs.TryGetValue(targetCore, out string? englishToken) &&
            ownCore?.ToLowerInvariant() == englishToken)
        {
            // Английский контекст защищает токен, русский допускает коррекцию. В нейтральном контексте
            // намерение определяет только Shift при первой клавише.
            bool firstShift = request.FirstKeyShifted ??
                (current.Text.Length > 0 && Rune.IsUpper(Rune.GetRuneAt(current.Text, 0)));
            if (previous == Language.English || (previous == null && !firstShift))
                return Keep(request, targetLanguage);
        }

        if (ownCore != null && ConflictPairs.TryGetValue(ownCore.ToLowerInvariant(), out string? conflict) &&
            targetCore == conflict && previous == null)
            return Keep(request, targetLanguage);

        // Контекст исходного языка защищает текущий вариант независимо от его оценки.
        if (incumbent is { InDictionary: true } && previous == current.Language)
            return Keep(request, targetLanguage);

        if (TextLength(target.Reading.Core) == 1 && previous != null && previous != targetLanguage)
            return Keep(request, targetLanguage);

        // Недавние языковые метки могут усилить достоверное текущее слово, но не восполняют недостаточные
        // признаки целевого варианта и не увеличивают разницу оценок для переключения.
        int recentBias = protectCurrent && !request.RecentContext.IsDefaultOrEmpty &&
            incumbent is { InDictionary: true } && !spellingTargetKnown &&
            TextLength(incumbent.Reading.Core) >= DetectionThresholds.LegacyMinimumBoundaryLength &&
            TextLength(target.Reading.Core) >= DetectionThresholds.LegacyMinimumBoundaryLength
            ? DetectionContext.IncumbentBias(request) : 0;

        if (incumbent != null && target.Score - incumbent.Score < thresholds.CollisionGap)
            return Keep(request, targetLanguage);

        if (incumbent is { InDictionary: true } && target.Score - incumbent.Score - recentBias < thresholds.IncumbentGap)
            return Keep(request, targetLanguage);

        return Switch(targetLanguage, target.Reading);
    }

    /// <summary>
    /// Ручное преобразование раскладки предпочитает оценённый целевой вариант, но принудительно выбирает
    /// другое полное представление, если детектор не рекомендует переключение.
    /// </summary>
    public LayoutCandidate? SwapTarget(DetectionRequest request)
    {
        if (!HasOtherLayout(request))
            return null;

        var result = Detect(request, protectCurrent: false);
        if (result.ShouldSwitch)
            return new LayoutCandidate(result.Replacement, result.TargetLanguage);

        return request.Alternative.Text.Length == 0
            ? null
            : new LayoutCandidate(request.Alternative.Text, request.Alternative.Language);
    }

    internal static bool HasOtherLayout(DetectionRequest request) =>
        request.Current.Language != request.Alternative.Language &&
        Enum.IsDefined(request.Current.Language) && Enum.IsDefined(request.Alternative.Language);

    private static DetectionResult Keep(DetectionRequest request, Language? context) =>
        new(false, request.Current.Language, request.Current.Text) { ContextLanguage = context };

    private static DetectionResult Switch(Language language, Projection reading) =>
        new(true, language, reading.Replacement) { ContextLanguage = language };

    private Candidate? ScoreCandidate(Language language, List<Projection> readings, DetectionRequest request,
        bool spellingKnown = false)
    {
        Projection? best = null;
        int dictionaryScore = 0;
        foreach (var reading in readings)
        {
            int score = ScoreWord(reading.Core, language, request.TechnicalVocabulary);
            if (spellingKnown)
                score = Math.Max(score, 80 + Math.Min(20, TextLength(reading.Core) * 2));
            // При равных оценках сохраняем полное отображение для обычных базовых слов.
            // Для сокращений и совпадений только в дополнительном словаре сохраняем явно введённую
            // пунктуацию, если буквенная часть одинакова в обоих вариантах.
            bool preferLiteralTail = best != null && score > 0 && score == dictionaryScore &&
                reading.Core == best.Core &&
                (CommonAbbreviations.Contains(language, reading.Core) ||
                 request.TechnicalVocabulary?.Contains(language, reading.Core) == true &&
                 ScoreWord(reading.Core, language) == 0);
            if (best == null || score > dictionaryScore || preferLiteralTail)
            {
                best = reading;
                dictionaryScore = score;
            }
        }

        if (best == null || IsMixedScript(best.Core))
            return null;

        bool learned = LearnedHitApplies(best.Core, language, request.LearnedWords);
        bool inDictionary = dictionaryScore > 0 || learned;
        int total = learned ? Math.Max(dictionaryScore, 80 + Math.Min(20, TextLength(best.Core) * 2)) : dictionaryScore;
        if (!CommonAbbreviations.Contains(language, best.Core))
            total += NGramAnalyzer.Score(best.Core, language);
        total += WordFrequency.Bonus(best.Core, language);

        if (total > 0 && language == request.PreviousLanguage)
            total += ContextBias;
        if (total > 0 && language == request.Current.Language)
            total += CurrentLayoutTieBreaker;

        return total > 0 ? new Candidate(language, best, total, inDictionary) : null;
    }

    private int ScoreWord(string word, Language language, TechnicalVocabulary? vocabulary = null)
    {
        string lowered = word.ToLowerInvariant();
        int length = TextLength(lowered);
        if (length == 1)
            return OneLetterWords(language).Contains(lowered) ? 70 : 0;
        if (length == 2)
            return TwoLetterWords(language).Contains(lowered) ? 84 : 0;
        return length >= 3 && (CommonAbbreviations.Contains(language, lowered) ||
            dictionary.Contains(language, lowered) || vocabulary?.Contains(language, lowered) == true)
            ? 80 + Math.Min(20, length * 2) : 0;
    }

    private static HashSet<string> OneLetterWords(Language language) =>
        language == Language.Russian ? OneLetterRussian : OneLetterEnglish;

    private static HashSet<string> TwoLetterWords(Language language) =>
        language == Language.Russian ? TwoLetterRussian : TwoLetterEnglish;

    public bool IsDictionaryWord(string word, Language language) =>
        Enum.IsDefined(language) && ScoreWord(word, language) > 0;

    public bool IsCleanReading(string core, Language language) =>
        Enum.IsDefined(language) && JunkMeter.IsClean(core, language, dictionary.GetPlausibleBigrams(language));

    public static bool LearnedHitApplies(string core, Language language,
        IReadOnlyDictionary<Language, IReadOnlySet<string>>? learnedWords) =>
        TextLength(core) >= 2 && learnedWords != null &&
        learnedWords.TryGetValue(language, out var active) && active.Contains(core.ToLowerInvariant()) &&
        !IsMixedScript(core);

    public static bool IsReservedForDisambiguation(string word, Language language)
    {
        string lowered = word.ToLowerInvariant();
        return language switch
        {
            Language.Russian => OneLetterRussian.Contains(lowered) || TwoLetterRussian.Contains(lowered) ||
                ConflictPairs.ContainsKey(lowered),
            Language.English => OneLetterEnglish.Contains(lowered) || TwoLetterEnglish.Contains(lowered) ||
                ConflictPairs.ContainsValue(lowered),
            _ => false
        };
    }

    private bool JunkOverrideFires(string? ownCore, string targetCore, DetectionRequest request, DetectionThresholds thresholds)
    {
        Language ownLanguage = request.Current.Language;
        Language targetLanguage = request.Alternative.Language;
        if (request.IsTerminal || ownCore == null || TextLength(ownCore) < 3 || TextLength(targetCore) < thresholds.MinimumBoundaryLength ||
            request.PreviousLanguage == ownLanguage || IsMixedScript(targetCore) ||
            ScoreWord(ownCore, ownLanguage, request.TechnicalVocabulary) != 0)
            return false;

        return JunkMeter.IsJunk(ownCore, ownLanguage, dictionary.GetPossibleBigrams(ownLanguage)) &&
            IsCleanReading(targetCore, targetLanguage);
    }

    public static bool ShouldSkip(string text) =>
        !LateShiftPattern.IsMatch(text) && SkipPatterns.Any(pattern => pattern.IsMatch(text));

    public static bool IsMixedScript(string text)
    {
        bool hasCyrillic = false, hasLatin = false;
        foreach (var rune in text.EnumerateRunes())
        {
            hasCyrillic |= IsCyrillic(rune);
            hasLatin |= IsLatin(rune);
            if (hasCyrillic && hasLatin)
                return true;
        }
        return false;
    }

    public static Language? DominantScriptLanguage(string text)
    {
        int cyrillic = 0, latin = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsCyrillic(rune))
                cyrillic++;
            else if (IsLatin(rune))
                latin++;
        }
        if (cyrillic == 0 && latin == 0)
            return null;
        return cyrillic >= latin ? Language.Russian : Language.English;
    }

    private static bool IsCyrillic(Rune rune) => rune.Value is >= 0x0400 and <= 0x04FF;
    private static bool IsLatin(Rune rune) => rune.Value is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
    internal static int TextLength(string text) => StringInfo.ParseCombiningCharacters(text).Length;

    /// <summary>Извлекает единственную непрерывную буквенную часть, если она существует.</summary>
    public static string? Core(string text)
    {
        int start = -1, end = -1;
        foreach (int offset in StringInfo.ParseCombiningCharacters(text))
        {
            if (Rune.IsLetter(Rune.GetRuneAt(text, offset)))
            {
                if (end >= 0)
                    return null;
                if (start < 0)
                    start = offset;
            }
            else if (start >= 0 && end < 0)
            {
                end = offset;
            }
        }

        return start < 0 ? null : text[start..(end < 0 ? text.Length : end)];
    }

    private static List<Projection> Projections(LayoutCandidate layout, string asTyped, bool allowInferredPeeling)
    {
        var readings = new List<Projection>(2);
        bool firstTypedIsLetter = StartsWithLetter(asTyped);
        void Add(string rendered, string suffix)
        {
            string? core = Core(rendered);
            if (core != null && (!firstTypedIsLetter || StartsWithLetter(rendered)))
                readings.Add(new Projection(core, rendered + suffix));
        }

        Add(layout.Text, "");

        // Отделяем суффикс, отображавшийся небуквенными символами в исходной раскладке; сохраняем его
        // буквально, если побеждает это отображение.
        int[] ownOffsets = StringInfo.ParseCombiningCharacters(asTyped);
        int headCount = ownOffsets.Length;
        while (headCount > 0 && !Rune.IsLetter(Rune.GetRuneAt(asTyped, ownOffsets[headCount - 1])))
            headCount--;

        if (headCount < ownOffsets.Length)
        {
            string suffix = asTyped[ownOffsets[headCount]..];
            if (layout.TextWithoutTrailingKeys is { } explicitHead)
            {
                // Физическая начальная часть может существовать, даже если ни одна из её клавиш не дала
                // символа в текущей раскладке.
                Add(explicitHead, suffix);
            }
            else if (allowInferredPeeling && headCount > 0)
            {
                int[] layoutOffsets = StringInfo.ParseCombiningCharacters(layout.Text);
                // При несовпадающих границах отображения вызывающая сторона должна явно передать вариант без
                // суффикса; предположение может привести к потере букв.
                if (layoutOffsets.Length == ownOffsets.Length)
                    Add(layout.Text[..layoutOffsets[headCount]], suffix);
            }
        }

        return readings;
    }

    private static bool StartsWithLetter(string text) =>
        text.Length > 0 && Rune.IsLetter(Rune.GetRuneAt(text, 0));
}
