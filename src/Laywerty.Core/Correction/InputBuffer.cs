using System.Collections.Immutable;

namespace Laywerty.Core.Correction;

/// <summary>
/// Модель слова с ограниченным числом слов, принадлежащих вызывающей стороне, с одним слотом истории.
/// Предоставляйте только явно подтвержденные входы в порядке их поступления вместе с контекстом после ввода;
/// не передавайте защищенный текст модели.
/// </summary>
public sealed class InputBuffer
{
    public const int MaxUnits = 64;
    private readonly List<BufferedUnit> units = [];
    private EditContext? currentContext;
    private WordLayout? currentLayout;

    public int Count => units.Count;
    public bool IsEmpty => units.Count == 0;

    public WordSnapshot? CurrentWord => units.Any(unit => unit.Kind != InputUnitKind.LeadingSymbol)
        ? new(currentContext!, currentLayout!, units.ToImmutableArray())
        : null;

    public CompletedWord? LastCompletedWord { get; private set; }

    public void Append(BufferedUnit unit, EditContext? context, WordLayout layout)
    {
        EditContext? previous = currentContext ?? LastCompletedWord?.Word.Context;
        LastCompletedWord = null;
        if (context?.CanEdit != true || (previous?.Identity == context.Identity && !context.IsSuccessorOf(previous)))
        {
            Reset();
            return;
        }

        if (currentContext?.Identity != context.Identity || currentLayout != layout)
            ClearCurrent();

        // Символ в начале запускает следующую операцию и отменяет любое предшествующее слово.
        if (unit.Kind == InputUnitKind.LeadingSymbol && units.Any(existing => existing.Kind != InputUnitKind.LeadingSymbol))
            ClearCurrent();

        if (units.Count == MaxUnits)
            units.RemoveAt(0);
        units.Add(unit);
        currentContext = context;
        currentLayout = layout;
    }

    public void RemoveLast(EditContext? context)
    {
        LastCompletedWord = null;
        if (context?.CanEdit != true || currentContext is null || !context.IsSuccessorOf(currentContext))
        {
            ClearCurrent();
            return;
        }

        if (units.Count > 0)
            units.RemoveAt(units.Count - 1);
        if (IsEmpty)
            ClearCurrent();
        else
            currentContext = context;
    }

    /// <summary>Отбросить текущий и завершенный текст.</summary>
    public void Reset()
    {
        ClearCurrent();
        LastCompletedWord = null;
    }

    /// <summary>
    /// Закройте текущее слово с подтвержденной смежной границей или явно перезагрузите его
    /// без завершающего текста (нулевая граница, тот же контекст). Необязательное количество колец передается
    /// только тогда, когда граница этого слова записала слот детектора.
    /// </summary>
    public void CompleteWord(EditContext? context, WordBoundary? boundary, int? ringWriteCount = null,
        bool replacementStarted = false)
    {
        var word = CurrentWord;
        bool empty = IsEmpty;
        var previous = LastCompletedWord;
        Reset();

        if (context?.CanEdit != true || replacementStarted || (boundary is not null && !boundary.KeepsWord))
            return;

        if (word is not null && (boundary is null ? context == word.Context : context.IsSuccessorOf(word.Context)))
        {
            LastCompletedWord = new CompletedWord(word with { Context = context }, boundary, ringWriteCount);
        }
        else if (empty && boundary?.IsCorrectableBoundary == true &&
                 previous is { Boundary: null } && context.IsSuccessorOf(previous.Word.Context))
        {
            LastCompletedWord = previous with { Word = previous.Word with { Context = context }, Boundary = boundary };
        }
    }

    /// <summary>
    /// После подтверждения явного преобразования сохраните только что установленное слово. Вызывающая сторона
    /// предоставляет его точные показания после редактирования, раскладку и границу, а также использует
    /// подтвержденный
    /// контекст из <see cref="CorrectionCoordinator.TryApplyWithResultAsync"/> или
    /// <see cref="CorrectionCoordinator.TryUndoWithResultAsync"/>. Никогда не воссоздавайте их
    /// из последующего запроса контекста, активной раскладки или неподтвержденной замены.
    /// </summary>
    public bool RearmCompletedWord(CompletedWord confirmed)
    {
        EditContext? previous = currentContext ?? LastCompletedWord?.Word.Context;
        Reset();

        var word = confirmed.Word;
        if (!word.Context.CanEdit ||
            (previous is not null && !word.Context.IsSuccessorOf(previous)) ||
            word.Units.IsDefaultOrEmpty || word.Units.Length > MaxUnits ||
            !word.Units.Any(unit => unit.Kind != InputUnitKind.LeadingSymbol) ||
            (confirmed.Boundary is not null && !confirmed.Boundary.KeepsWord))
            return false;

        LastCompletedWord = confirmed;
        return true;
    }

    internal void ApplyReset(ContextResetScope scope)
    {
        if (scope.HasFlag(ContextResetScope.WordModel))
            ClearCurrent();
        else if (scope.HasFlag(ContextResetScope.RunAndLead))
        {
            units.RemoveAll(unit => unit.Kind == InputUnitKind.LeadingSymbol);
            if (IsEmpty)
                ClearCurrent();
        }

        if (scope.HasFlag(ContextResetScope.History))
            LastCompletedWord = null;
    }

    private void ClearCurrent()
    {
        units.Clear();
        currentContext = null;
        currentLayout = null;
    }
}
