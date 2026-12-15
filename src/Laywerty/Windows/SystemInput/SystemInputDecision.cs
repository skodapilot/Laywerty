using Laywerty.Core;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;
using Laywerty.Windows.Layouts;

namespace Laywerty.Windows.SystemInput;

/// <summary>
/// Финализированная коррекция слова: текст замены, раскладка, на которой он должен
/// появиться (null, когда раскладка не изменилась), изменяется ли раскладка при
/// коррекции и произошла ли она через механизм обучения слов.
/// </summary>
public readonly record struct CorrectedWord(string Replacement, string? TargetLayoutId, bool SwitchLayout, bool WasLearned)
{
    internal bool IsStructured { get; init; }
    internal int PrefixLength { get; init; }
    internal string? LastWord { get; init; }
}

/// <summary>
/// Принимает решение о коррекции одного слова на основе разрешённой активной пары
/// раскладок. Это чистый механизм принятия решений без изменяемого состояния:
/// вызывающие стороны предоставляют слово, введённое в текущей раскладке и
/// разрешённые текущий/альтернативный дескрипторы. Дополнительная техническая лексика
/// используется только на границе слова.
/// </summary>
public sealed class SystemInputDecision
{
    private readonly LanguageDetector detector;
    private readonly InstantCorrectionAnalyzer instant;
    private readonly ExceptionsService exceptions;
    private readonly SwitcherSettings settings;
    private readonly IWordDictionary dictionary;
    private readonly TypoCorrector? typoCorrector;
    private readonly LearningEvidence? learning;
    private readonly TechnicalVocabulary? technicalVocabulary;

    public SystemInputDecision(LanguageDetector detector, InstantCorrectionAnalyzer instant,
        ExceptionsService exceptions, SwitcherSettings settings, IWordDictionary dictionary,
        TypoCorrector? typoCorrector = null, LearningEvidence? learning = null,
        TechnicalVocabulary? technicalVocabulary = null)
    {
        this.detector = detector;
        this.instant = instant;
        this.exceptions = exceptions;
        this.settings = settings;
        this.dictionary = dictionary;
        this.typoCorrector = typoCorrector;
        this.learning = learning;
        this.technicalVocabulary = technicalVocabulary;
    }

    /// <summary>Принимает решение о коррекции завершённого слова на границе слова.</summary>
    public CorrectedWord? EvaluateBoundary(string word, LayoutDescriptor current, LayoutDescriptor alternative,
        Language? previousLanguage, bool capitalizeSentenceStart = false) =>
        EvaluateBoundary(word, current, alternative, previousLanguage, capitalizeSentenceStart, previousLanguage);

    internal CorrectedWord? EvaluateBoundary(string word, LayoutDescriptor current, LayoutDescriptor alternative,
        Language? previousLanguage, bool capitalizeSentenceStart, Language? shortContextLanguage)
    {
        if (!TryResolve(word, current, alternative, out string alt))
            return null;

        var vocabulary = settings.UseTechnicalVocabulary ? technicalVocabulary : null;
        string? core = vocabulary is not null ? LanguageDetector.Core(word) : null;
        if (vocabulary is not null &&
            (vocabulary.IsProtected(word) || core != null && vocabulary.IsProtected(core)))
            return null;

        bool excepted = IsExcepted(word);
        if (TryStructured(word, alt, current, alternative, excepted, terminal: true, out var structured))
            return structured;
        if (TryLiteral(word, current, excepted, capitalizeSentenceStart, out CorrectedWord? literal))
            return literal;
        if (excepted)
            return null;

        if (settings.IsShortWordCorrectionEnabled && IsShortWord(word))
        {
            if (ShortAlternative(word, current, alternative) is { } shortWord)
                return shortContextLanguage == alternative.Language
                    ? new CorrectedWord(CapitalizeSentence(shortWord, capitalizeSentenceStart), alternative.Id, true, false)
                    : null;
            if (IsProtectedShortWord(word, current.Language!.Value))
            {
                string? normalized = capitalizeSentenceStart ? NormalizeCase(word, true) : null;
                return normalized is null ? null : new CorrectedWord(normalized, current.Id, false, false);
            }
        }

        var reading = BuildRequest(word, alt, current, alternative, previousLanguage, bufferedKeyCount: null)
            with { TechnicalVocabulary = vocabulary };
        var result = detector.Detect(reading);
        if (result.ShouldSwitch)
            return new CorrectedWord(CapitalizeSentence(result.Replacement, capitalizeSentenceStart),
                alternative.Id, true, result.WasLearned ||
                (LanguageDetector.Core(result.Replacement) is { } targetCore &&
                 LanguageDetector.LearnedHitApplies(targetCore, alternative.Language!.Value, reading.LearnedWords)));

        if (settings.IsTypoCorrectionEnabled &&
            !(core != null && vocabulary?.Contains(current.Language!.Value, core) == true) &&
            !LanguageDetector.LearnedHitApplies(word.TrimEnd('.', ',', '!', '?', ':', ';'),
                current.Language!.Value, settings.IsLearningEnabled ? learning?.LearnedWords : null) &&
            typoCorrector?.Correct(word, current.Language!.Value, exceptions, settings.IsYoficatorEnabled) is { } corrected)
            return new CorrectedWord(CapitalizeSentence(corrected, capitalizeSentenceStart), current.Id, false, false);

        string? replacement = capitalizeSentenceStart ? NormalizeCase(word, capitalizeSentenceStart: true) : null;
        return replacement is not null ? new CorrectedWord(replacement, current.Id, false, false) : null;
    }

    /// <summary>Принимает решение о коррекции в середине слова. Заглавная буква начала предложения
    /// применяется при смене раскладки; самостоятельные исправления регистра, опечаток и ё ждут границы.</summary>
    public CorrectedWord? EvaluateInstant(string word, LayoutDescriptor current, LayoutDescriptor alternative,
        Language? previousLanguage, int bufferedKeyCount, bool capitalizeSentenceStart = false)
    {
        if (!TryResolve(word, current, alternative, out string alt))
            return null;
        if (IsExcepted(word))
            return null;
        if (TryStructured(word, alt, current, alternative, excepted: false, terminal: false, out var structured))
            return structured;
        if (settings.IsLearningEnabled && learning?.InstantLearnedWords.TryGetValue(current.Language!.Value, out var learned) == true &&
            learned.Any(candidate => candidate.StartsWith(word, StringComparison.OrdinalIgnoreCase)))
            return null;

        var reading = BuildRequest(word, alt, current, alternative, previousLanguage, bufferedKeyCount);
        var result = instant.Evaluate(reading);
        return result.ShouldSwitch
            ? new CorrectedWord(CapitalizeSentence(result.Replacement, capitalizeSentenceStart),
                alternative.Id, true, result.WasLearned)
            : null;
    }

    /// <summary>
    /// Принимает решение об явном, принудительном преобразовании раскладки. Исправления опечаток,
    /// умная капитализация и преобразования ё намеренно пропускаются, а исключения
    /// никогда не отклоняются. Числовые разделители исправляются без смены раскладки.
    /// </summary>
    public CorrectedWord? EvaluateManual(string word, LayoutDescriptor current, LayoutDescriptor alternative,
        Language? previousLanguage)
    {
        if (!TryResolve(word, current, alternative, out string alt))
            return null;

        if (StructuredTokenCorrection.ManualNumericReplacement(word, current, alternative) is { } numeric)
            return new CorrectedWord(numeric, current.Id, false, false) { IsStructured = true };

        var reading = BuildRequest(word, alt, current, alternative, previousLanguage, bufferedKeyCount: null);
        var target = detector.SwapTarget(reading);
        return target is null ? null : new CorrectedWord(target.Text, alternative.Id, true, false)
        {
            IsStructured = StructuredTokenCorrection.IsNumeric(word) ||
                StructuredTokenCorrection.IsAddressOrFile(word) ||
                StructuredTokenCorrection.IsAddressOrFile(target.Text)
        };
    }

    private bool TryStructured(string word, string alt, LayoutDescriptor current, LayoutDescriptor alternative,
        bool excepted, bool terminal, out CorrectedWord? correction)
    {
        correction = null;
        if (excepted)
            return false;
        if (settings.IsNumericCorrectionEnabled)
        {
            if (StructuredTokenCorrection.NumericReplacement(word, current, alternative, terminal) is { } number)
            {
                correction = new CorrectedWord(number, current.Id, false, false) { IsStructured = true };
                return true;
            }
            if (StructuredTokenCorrection.IsNumeric(word))
                return true;
        }
        if (!settings.IsStructuredCorrectionEnabled)
            return false;
        if (StructuredTokenCorrection.IsAddressOrFile(word))
            return true;
        if (current.Language != Language.Russian || alternative.Language != Language.English ||
            detector.IsDictionaryWord(word, Language.Russian) ||
            dictionary.HasPrefix(Language.Russian, word.ToLowerInvariant()))
            return false;
        if (StructuredTokenCorrection.ProjectedReplacement(word, alt) is { } replacement)
        {
            correction = new CorrectedWord(replacement, alternative.Id, true, false) { IsStructured = true };
            return true;
        }
        return StructuredTokenCorrection.IsProjectedStructure(alt, complete: false);
    }

    private static bool IsShortWord(string word) => word.Length is 1 or 2 && word.All(char.IsLetter);

    private bool IsProtectedShortWord(string word, Language language) =>
        word.Any(char.IsUpper) ||
        language == Language.Russian && word is "шт" or "кг" or "см" or "мм" or "км" or "мг" or "мл" or "гр" ||
        detector.IsDictionaryWord(word, language) ||
        LanguageDetector.LearnedHitApplies(word.ToLowerInvariant(), language,
            settings.IsLearningEnabled ? learning?.LearnedWords : null) ||
        (settings.UseTechnicalVocabulary && technicalVocabulary?.IsProtected(word) == true);

    internal string? ShortAlternative(string word, LayoutDescriptor current, LayoutDescriptor alternative)
    {
        if (!settings.IsShortWordCorrectionEnabled || !IsShortWord(word) ||
            !TryResolve(word, current, alternative, out string alt) || !IsShortWord(alt) ||
            IsExcepted(word) || IsProtectedShortWord(word, current.Language!.Value))
            return null;
        return detector.IsDictionaryWord(alt, alternative.Language!.Value) ? alt : null;
    }

    internal CorrectedWord? EvaluateShortPair(string previous, string word, LayoutDescriptor current,
        LayoutDescriptor alternative, bool boundary, bool capitalizeSentenceStart, string gap = "")
    {
        if (ShortAlternative(previous, current, alternative) is not { } shortWord ||
            word.Length < 3 || IsExcepted(word) ||
            !TryResolve(word, current, alternative, out string alt))
            return null;

        string ownCore = boundary ? word.TrimEnd('.', ',', '!', '?', ':', ';') : word;
        string targetCore = boundary ? alt.TrimEnd('.', ',', '!', '?', ':', ';') : alt;
        if (boundary && (!targetCore.All(char.IsLetter) ||
            !detector.IsDictionaryWord(targetCore, alternative.Language!.Value)) &&
            ownCore.Length != word.Length && TryResolve(ownCore, current, alternative, out string projectedCore))
        {
            targetCore = projectedCore;
            alt = projectedCore + word[ownCore.Length..];
        }
        Language ownLanguage = current.Language!.Value;
        Language targetLanguage = alternative.Language!.Value;
        if (targetCore.Length < 3 || !targetCore.All(char.IsLetter) ||
            !detector.IsDictionaryWord(targetCore, targetLanguage) || IsExcepted(ownCore) ||
            detector.IsDictionaryWord(ownCore, ownLanguage) ||
            LanguageDetector.LearnedHitApplies(ownCore.ToLowerInvariant(), ownLanguage,
                settings.IsLearningEnabled ? learning?.LearnedWords : null) ||
            (!boundary && dictionary.HasPrefix(ownLanguage, ownCore.ToLowerInvariant())) ||
            (settings.UseTechnicalVocabulary && technicalVocabulary?.IsProtected(ownCore) == true))
            return null;

        return new CorrectedWord(CapitalizeSentence(shortWord, capitalizeSentenceStart) + " " + gap + alt,
            alternative.Id, true, false)
        {
            PrefixLength = previous.Length + 1 + gap.Length,
            LastWord = alt
        };
    }

    /// <summary>
    /// Исправляет короткое слово перед латинским названием без смены раскладки.
    /// </summary>
    internal CorrectedWord? EvaluateShortBeforeTerm(string previous, string gap, string word, LayoutDescriptor current,
        LayoutDescriptor alternative, Language? phraseLanguage, bool capitalizeSentenceStart)
    {
        if (current.Language != Language.English || alternative.Language != Language.Russian ||
            ShortAlternative(previous, current, alternative) is not { } shortWord || IsExcepted(word))
            return null;
        string core = word.TrimEnd('.', ',', '!', '?', ':', ';');
        // Известное обозначение может следовать за предлогом, но не подтверждает местоимение перед ним.
        if (phraseLanguage != Language.Russian &&
            (phraseLanguage is not null ||
                shortWord is not ("на" or "по" or "из" or "за" or "от" or "до" or "во" or "со" or "ко" or "об") ||
                !CommonLatinTerms.Contains(core) ||
                LanguageDetector.IsReservedForDisambiguation(previous, Language.English)))
            return null;
        if (core.Length < 2 || !core.Any(char.IsAsciiLetter) ||
            !core.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ||
            !IsShortContextGap(core) && detector.IsDictionaryWord(core, Language.English) ||
            TryResolve(core, current, alternative, out string projected) &&
                detector.IsDictionaryWord(projected, Language.Russian))
            return null;
        return new CorrectedWord(CapitalizeSentence(shortWord, capitalizeSentenceStart) + " " + gap + word,
            current.Id, false, false)
        {
            PrefixLength = previous.Length + 1 + gap.Length,
            LastWord = word
        };
    }

    internal CorrectedWord? EvaluateSentencePeriod(string word, string beforeSwitch, LayoutDescriptor current,
        LayoutDescriptor alternative)
    {
        if (current.Language != Language.English || alternative.Language != Language.Russian ||
            word.Length != beforeSwitch.Length + 1 || !word.EndsWith('/'))
            return null;

        // После мгновенной смены раскладки клавиша русской точки даёт слеш. Восстанавливаем точку,
        // если слеш завершил автоматически исправленное слово и после него не продолжили путь.
        string stem = word[..^1];
        if (IsExcepted(word) || IsExcepted(stem) || !stem.All(char.IsAsciiLetter) ||
            !detector.IsDictionaryWord(stem, Language.English) ||
            !TryResolve(beforeSwitch, alternative, current, out string projected) ||
            !string.Equals(stem, projected, StringComparison.OrdinalIgnoreCase))
            return null;

        return new CorrectedWord(stem + ".", alternative.Id, true, false) { IsStructured = true };
    }

    internal bool CanDeferRussianComma(string word, LayoutDescriptor current, LayoutDescriptor alternative,
        Language? phraseLanguage)
    {
        if (!settings.IsShortWordCorrectionEnabled || current.Language != Language.English ||
            alternative.Language != Language.Russian || phraseLanguage == Language.English ||
            word.Length < 4 || !word.EndsWith('?') || IsExcepted(word) ||
            !TryResolve("?", current, alternative, out string punctuation) || punctuation != ",")
            return false;

        string stem = word[..^1];
        return stem.All(char.IsAsciiLetter) && !IsExcepted(stem) &&
            (phraseLanguage == Language.Russian || WordEvidence(stem, current) is null);
    }

    internal CorrectedWord? EvaluateRussianCommaContinuation(string word, LayoutDescriptor current,
        LayoutDescriptor alternative)
    {
        // Союз «но» подтверждает запятую, набранную английской раскладкой как вопросительный знак.
        if (ShortAlternative(word, current, alternative) != "но")
            return null;

        return new CorrectedWord(", но", alternative.Id, true, false) { PrefixLength = 2, LastWord = "но" };
    }

    /// <summary>Токен, который не определяет язык фразы: число или общепринятое латинское обозначение.</summary>
    internal static bool IsShortContextGap(string word) =>
        word.Length is > 0 and <= 16 && word.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or ',' or '-') &&
        (word.All(c => char.IsAsciiDigit(c) || c is '.' or ',') && char.IsAsciiDigit(word[0]) && char.IsAsciiDigit(word[^1]) ||
            word.Length is >= 2 and <= 5 && word.Any(char.IsAsciiLetter) &&
                word.All(c => char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c)) ||
            CommonLatinTerms.Contains(word));

    private static readonly HashSet<string> CommonLatinTerms = new(StringComparer.OrdinalIgnoreCase)
    {
        "usb", "hdmi", "vga", "dvi", "wi-fi", "wifi", "bluetooth", "nfc", "gps", "lan", "sd", "microsd", "type-c",
        "ssd", "hdd", "ram", "cpu", "gpu", "pc", "tv", "led", "lcd", "cd", "dvd", "mp3", "pdf", "jpg", "png",
        "sms", "email", "e-mail", "ip", "dns", "vpn", "vps", "url", "api", "ssh", "ftp", "http", "https", "html", "css",
        "sql", "json", "xml", "id", "pin", "sim", "qr", "os", "ui", "ux", "ai", "it", "ok",
        "windows", "linux", "android", "ios", "macos", "iphone", "ipad", "google", "yandex", "telegram",
        "whatsapp", "youtube", "github", "excel", "word", "powerpoint", "outlook", "chrome", "firefox", "steam"
    };

    internal bool IsNeutralToken(string word, LayoutDescriptor current, LayoutDescriptor alternative)
    {
        if (settings.IsNumericCorrectionEnabled && StructuredTokenCorrection.IsNumeric(word) ||
            settings.IsStructuredCorrectionEnabled && StructuredTokenCorrection.IsAddressOrFile(word))
            return true;
        return settings.IsStructuredCorrectionEnabled && current.Language == Language.Russian &&
            TryResolve(word, current, alternative, out string alt) &&
            !detector.IsDictionaryWord(word, Language.Russian) &&
            StructuredTokenCorrection.ProjectedReplacement(word, alt) is not null;
    }

    internal Language? WordEvidence(string word, LayoutDescriptor layout) =>
        layout.Language is { } language && word.All(char.IsLetter) && detector.IsDictionaryWord(word, language)
            ? language : null;

    private static bool TryResolve(string word, LayoutDescriptor current, LayoutDescriptor alternative, out string alt)
    {
        alt = "";
        if (current.Language is not { } currentLanguage || alternative.Language is not { } alternativeLanguage ||
            currentLanguage == alternativeLanguage)
            return false;
        if (!LayoutProjection.TryConvertText(current.Id!, alternative.Id!, word, out string? converted) ||
            string.IsNullOrEmpty(converted))
            return false;
        alt = converted;
        return true;
    }

    /// <summary>Преобразования литералов одного языка (умная капитализация,
    /// ё) для простого буквенного слова.</summary>
    private bool TryLiteral(string word, LayoutDescriptor current, bool excepted, bool capitalizeSentenceStart,
        out CorrectedWord? correction)
    {
        correction = null;
        if (excepted)
            return false;

        string replacement = NormalizeCase(word, capitalizeSentenceStart: false) ?? word;
        if (settings.IsYoficatorEnabled && current.Language == Language.Russian)
        {
            string core = replacement.TrimEnd('.', '!', '?', ',', ':', ';');
            if (core.Length > 0 && core.All(char.IsLetter) && !exceptions.IsWordExcepted(core) &&
                Yoficator.Yoficate(core, dictionary) is { } yoficated)
                replacement = yoficated + replacement[core.Length..];
        }
        if (replacement == word)
            return false;

        correction = new CorrectedWord(CapitalizeSentence(replacement, capitalizeSentenceStart), current.Id, false, false);
        return true;
    }

    internal string CapitalizeSentence(string word, bool capitalizeSentenceStart) =>
        capitalizeSentenceStart ? NormalizeCase(word, capitalizeSentenceStart: true) ?? word : word;

    private string? NormalizeCase(string word, bool capitalizeSentenceStart)
    {
        if (!settings.IsSmartCaseEnabled)
            return null;
        string core = word.TrimEnd('.', '!', '?', ',', ':', ';');
        return !exceptions.IsWordExcepted(core) &&
            SmartCaseNormalizer.Normalize(core, capitalizeSentenceStart) is { } normalized
            ? normalized + word[core.Length..] : null;
    }

    private bool IsExcepted(string word) =>
        exceptions.IsWordExcepted(word) || (settings.IsLearningEnabled &&
            (exceptions.IsAutoLearned(word) || exceptions.IsAutoLearned(word.TrimEnd('.', ',', '!', '?', ':', ';'))));

    private DetectionRequest BuildRequest(string word, string alt, LayoutDescriptor current,
        LayoutDescriptor alternative, Language? previousLanguage, int? bufferedKeyCount) =>
        new(
            new LayoutCandidate(word, current.Language!.Value),
            new LayoutCandidate(alt, alternative.Language!.Value),
            previousLanguage)
        {
            AlternativeFirst = settings.ActiveLayoutIds.Length > 0 && settings.ActiveLayoutIds[0] == alternative.Id,
            BufferedKeyCount = bufferedKeyCount,
            LearnedWords = settings.IsLearningEnabled ? learning?.LearnedWords : null,
            InstantLearnedWords = settings.IsLearningEnabled ? learning?.InstantLearnedWords : null
        };
}
