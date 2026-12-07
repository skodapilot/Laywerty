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
public readonly record struct CorrectedWord(string Replacement, string? TargetLayoutId, bool SwitchLayout, bool WasLearned);

/// <summary>
/// Принимает решение о коррекции одного слова на основе разрешённой активной пары
/// раскладок. Это чистый механизм принятия решений без изменяемого состояния:
/// вызывающие стороны предоставляют слово, введённое в текущей раскладке и
/// разрешённые текущий/альтернативный дескрипторы.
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

    public SystemInputDecision(LanguageDetector detector, InstantCorrectionAnalyzer instant,
        ExceptionsService exceptions, SwitcherSettings settings, IWordDictionary dictionary,
        TypoCorrector? typoCorrector = null, LearningEvidence? learning = null)
    {
        this.detector = detector;
        this.instant = instant;
        this.exceptions = exceptions;
        this.settings = settings;
        this.dictionary = dictionary;
        this.typoCorrector = typoCorrector;
        this.learning = learning;
    }

    /// <summary>Принимает решение о коррекции завершённого слова на границе слова.</summary>
    public CorrectedWord? EvaluateBoundary(string word, LayoutDescriptor current, LayoutDescriptor alternative,
        Language? previousLanguage, bool capitalizeSentenceStart = false)
    {
        if (!TryResolve(word, current, alternative, out string alt))
            return null;

        bool excepted = IsExcepted(word);
        if (TryLiteral(word, current, excepted, capitalizeSentenceStart, out CorrectedWord? literal))
            return literal;
        if (excepted)
            return null;

        var reading = BuildRequest(word, alt, current, alternative, previousLanguage, bufferedKeyCount: null);
        var result = detector.Detect(reading);
        if (result.ShouldSwitch)
            return new CorrectedWord(CapitalizeSentence(result.Replacement, capitalizeSentenceStart),
                alternative.Id, true, result.WasLearned ||
                (LanguageDetector.Core(result.Replacement) is { } targetCore &&
                 LanguageDetector.LearnedHitApplies(targetCore, alternative.Language!.Value, reading.LearnedWords)));

        if (settings.IsTypoCorrectionEnabled &&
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
    /// никогда не отклоняются: ручное преобразование всегда создаёт отображение другой
    /// раскладки (или null, если пара или проекция не могут быть разрешены).
    /// </summary>
    public CorrectedWord? EvaluateManual(string word, LayoutDescriptor current, LayoutDescriptor alternative,
        Language? previousLanguage)
    {
        if (!TryResolve(word, current, alternative, out string alt))
            return null;

        var reading = BuildRequest(word, alt, current, alternative, previousLanguage, bufferedKeyCount: null);
        var target = detector.SwapTarget(reading);
        return target is null ? null : new CorrectedWord(target.Text, alternative.Id, true, false);
    }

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
