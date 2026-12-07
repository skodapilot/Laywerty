using Laywerty.Core.Detection;
using static Laywerty.Core.Correction.ContextResetScope;

namespace Laywerty.Core.Correction;

public enum ContextResetReason
{
    ExternalLayoutChange,
    SecureInput,
    Stale,
    Backspace,
    NavigationKey,
    EditingInvalidated,
    Undo
}

[Flags]
public enum ContextResetScope
{
    None = 0,
    WordModel = 1 << 0,
    RunAndLead = 1 << 1,
    History = 1 << 2,
    AutoLearn = 1 << 3,
    UndoRecord = 1 << 4,
    InstantGate = 1 << 5,
    Sentence = 1 << 6,
    DetectorContext = 1 << 7,
    Feedback = 1 << 8,
    Island = 1 << 9
}

/// <summary>Матрица сброса контекста оригинального проекта, дополненная сбросом отмены при защищённом
/// вводе.</summary>
public static class ContextResetPolicy
{
    public static ContextResetScope ScopeFor(ContextResetReason reason) => reason switch
    {
        ContextResetReason.ExternalLayoutChange =>
            WordModel | RunAndLead | History | InstantGate | Sentence | DetectorContext | Feedback | Island,
        ContextResetReason.SecureInput =>
            WordModel | RunAndLead | History | AutoLearn | UndoRecord | Sentence | DetectorContext | Feedback | Island,
        ContextResetReason.Stale => WordModel | RunAndLead | Feedback | Island,
        ContextResetReason.Backspace => RunAndLead | History | UndoRecord | InstantGate | Feedback | Island,
        ContextResetReason.NavigationKey =>
            WordModel | RunAndLead | History | AutoLearn | UndoRecord | Sentence | DetectorContext | Feedback | Island,
        ContextResetReason.EditingInvalidated =>
            WordModel | RunAndLead | History | AutoLearn | UndoRecord | InstantGate | Sentence | DetectorContext | Feedback | Island,
        ContextResetReason.Undo => DetectorContext | Feedback | Island,
        _ => throw new ArgumentOutOfRangeException(nameof(reason))
    };

    /// <summary>
    /// Применяет матрицу к модели слова вызывающей стороны и проверенному состоянию детектора.
    /// Используйте ApplyAsync, когда вызывающая сторона также владеет координатором коррекции.
    /// Backspace изменяет слово отдельно.
    /// </summary>
    public static void Apply(ContextResetReason reason, InputBuffer buffer, DetectionContext detectorContext,
        InstantCorrectionGate instantGate)
    {
        var scope = ScopeFor(reason);
        buffer.ApplyReset(scope);
        if (scope.HasFlag(DetectorContext))
            detectorContext.ResetContext();
        if (scope.HasFlag(InstantGate))
            instantGate.Reset();
    }

    /// <summary>
    /// Одновременно сбрасывает состояние слова, детектора и сериализованной отмены.
    /// Остальные флаги области применяются к состоянию вызывающей стороны вне этой модели.
    /// </summary>
    public static async ValueTask ApplyAsync(ContextResetReason reason, InputBuffer buffer,
        DetectionContext detectorContext, InstantCorrectionGate instantGate, CorrectionCoordinator coordinator)
    {
        Apply(reason, buffer, detectorContext, instantGate);
        await coordinator.ResetAsync(reason).ConfigureAwait(false);
    }
}
