using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Laywerty.Core.Detection;

namespace Laywerty.Core.Correction;

public enum InputUnitKind
{
    Letter,
    AlphabetAmbiguous,
    LeadingSymbol
}

/// <summary>Единица ввода, классифицированная вызывающей стороной, с буквальными представлениями и сведениями
/// о регистре.</summary>
public sealed record BufferedUnit(string Original, string Alternative, InputUnitKind Kind,
    bool Shifted = false, bool CapsLocked = false)
{
    public override string ToString() => nameof(BufferedUnit);
}

public sealed record WordLayout(Language OriginalLanguage, Language AlternativeLanguage,
    string? OriginalLayoutId = null, string? AlternativeLayoutId = null);

public enum WordBoundaryKind
{
    PlainSpace,
    Literal,
    ContextEnding
}

public sealed record WordBoundary(WordBoundaryKind Kind, string Original, string Alternative)
{
    /// <summary>Только обычный пробел является исправляемым разделителем (не Enter, Tab или
    /// Escape).</summary>
    public bool IsCorrectableBoundary => Kind == WordBoundaryKind.PlainSpace && Original == " " && Alternative == " ";

    internal bool KeepsWord => IsCorrectableBoundary ||
        (Kind == WordBoundaryKind.Literal && Original.Length != 0 && Alternative.Length != 0);

    public override string ToString() => nameof(WordBoundary);
}

/// <summary>Временный неизменяемый снимок слова с явно заданными представлениями раскладок.</summary>
public sealed record WordSnapshot(EditContext Context, WordLayout Layout, ImmutableArray<BufferedUnit> Units)
{
    public DetectionRequest CreateDetectionRequest(DetectionContext context, bool isTerminal = false)
    {
        // Начальные символы участвуют в редактировании, но не в оценке слова.
        var core = Units.Where(unit => unit.Kind != InputUnitKind.LeadingSymbol).ToArray();
        string original = string.Concat(core.Select(unit => unit.Original));
        string alternative = string.Concat(core.Select(unit => unit.Alternative));
        var originalCandidate = new LayoutCandidate(original, Layout.OriginalLanguage);
        var alternativeCandidate = new LayoutCandidate(alternative, Layout.AlternativeLanguage);
        int[] offsets = StringInfo.ParseCombiningCharacters(original);
        int graphemeCount = offsets.Length;
        while (graphemeCount > 0 && !Rune.IsLetter(Rune.GetRuneAt(original, offsets[graphemeCount - 1])))
            graphemeCount--;

        // Передавая представления без завершающих символов, убедитесь, что видимый небуквенный суффикс
        // начинается на границе единицы ввода.
        // Пустые представления перед суффиксом относятся к физической начальной части.
        if (graphemeCount < offsets.Length)
        {
            int suffixOffset = offsets[graphemeCount];
            int headLength = 0;
            int renderedLength = 0;
            while (headLength < core.Length &&
                   (renderedLength < suffixOffset || core[headLength].Original.Length == 0))
            {
                renderedLength += core[headLength].Original.Length;
                headLength++;
            }

            if (renderedLength == suffixOffset)
            {
                originalCandidate = originalCandidate with { TextWithoutTrailingKeys = original[..suffixOffset] };
                alternativeCandidate = alternativeCandidate with
                {
                    TextWithoutTrailingKeys = string.Concat(core.Take(headLength).Select(unit => unit.Alternative))
                };
            }
        }

        return new DetectionRequest(originalCandidate, alternativeCandidate, context.PreviousLanguage, isTerminal)
        {
            AllowInferredTrailingKeyPeeling = false,
            BufferedKeyCount = core.Length,
            FirstKeyShifted = core.Length > 0 ? core[0].Shifted : null
        };
    }

    /// <summary>
    /// Предпочитает оценённый детектором вариант ручного исправления; принудительно выбирает весь
    /// альтернативный вариант, только когда детектор не рекомендует переключение. Возвращает null, если
    /// подходящего варианта нет.
    /// </summary>
    public CorrectionRequest? CreateManualCorrection(LanguageDetector detector, DetectionContext context,
        bool isTerminal = false) =>
        detector.SwapTarget(CreateDetectionRequest(context, isTerminal)) is { } target
            ? BuildCorrection(target.Text)
            : null;

    /// <summary>
    /// Использует результат детектора для этого снимка, сохраняя буквальный текст замены, включая отделённую
    /// пунктуацию.
    /// </summary>
    public CorrectionRequest? CreateCorrection(DetectionResult result)
    {
        if (!result.ShouldSwitch || result.TargetLanguage != Layout.AlternativeLanguage)
            return null;

        return BuildCorrection(result.Replacement);
    }

    private CorrectionRequest BuildCorrection(string replacement)
    {
        string lead = string.Concat(Units.Where(unit => unit.Kind == InputUnitKind.LeadingSymbol)
            .Select(unit => unit.Alternative));
        return new(Context, string.Concat(Units.Select(unit => unit.Original)), lead + replacement,
            Layout.OriginalLanguage, Layout.AlternativeLanguage)
        {
            OriginalLayoutId = Layout.OriginalLayoutId,
            TargetLayoutId = Layout.AlternativeLayoutId
        };
    }

    public override string ToString() => nameof(WordSnapshot);
}

/// <summary>
/// Последнее завершённое слово, подходящее для обработки (с зафиксированной раскладкой и границей).
/// Граница null означает слово, явно возвращённое в состояние готовности без завершающего текста.
/// </summary>
public sealed record CompletedWord(WordSnapshot Word, WordBoundary? Boundary, int? RingWriteCount)
{
    public CorrectionRequest? CreateManualCorrection(LanguageDetector detector, DetectionContext context,
        bool isTerminal = false) =>
        Word.CreateManualCorrection(detector, context, isTerminal) is { } request ? WithTrailing(request) : null;

    public CorrectionRequest? CreateCorrection(DetectionResult result) =>
        Word.CreateCorrection(result) is { } request ? WithTrailing(request) : null;

    /// <summary>Заменяет последнюю запись детектора, только если она создана при обработке этой
    /// границы.</summary>
    public bool OwnsLastSlot(DetectionContext context) =>
        !context.ContextSlots.IsEmpty && RingWriteCount == context.RingWriteCount;

    private CorrectionRequest WithTrailing(CorrectionRequest request) =>
        request with
        {
            Original = request.Original + Boundary?.Original,
            Replacement = request.Replacement + Boundary?.Alternative
        };

    public override string ToString() => nameof(CompletedWord);
}
