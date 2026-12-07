using Laywerty.Core.Detection;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Personalization;

public enum FeedbackVerdict
{
    Disabled,
    ManualFix,
    ToggleOfManualFix,
    RevertOfAutoCorrection,
    RevertOfRevert
}

/// <summary>
/// Одноразовая классификация явной обратной связи по авторизованным парам исправлений. Сохраняет только
/// ожидающие слоты транзакций в памяти; владелец сбрасывает при изменении контекста или согласия.
/// </summary>
public sealed class CorrectionFeedbackTracker(
    SwitcherSettings settings, LearnedWordsStore manual, PersonalFrequencyStore frequency)
{
    private sealed record AutoCorrection(LayoutCandidate Original, LayoutCandidate Corrected, bool WasLearned, DateTimeOffset At);
    private sealed record ManualConfirmation(string Word, Language Source, Language Target, DateTimeOffset At);
    private sealed record Revert(LayoutCandidate Original, DateTimeOffset At);

    private readonly ExceptionsService exceptions = new(settings);
    private AutoCorrection? pendingAuto;
    private ManualConfirmation? pendingManual;
    private Revert? pendingRevert;

    public void RecordAutoCorrection(LayoutCandidate original, LayoutCandidate corrected, bool wasLearned, DateTimeOffset at)
    {
        if (!settings.IsLearningEnabled)
        {
            Reset();
            return;
        }

        pendingAuto = ValidPair(original, corrected) ? new AutoCorrection(original, corrected, wasLearned, at) : null;
    }

    /// <summary>Применяет предоставленную обратную связь к хранилищам и изученным исключениям в правильном
    /// порядке приоритета.</summary>
    public FeedbackVerdict ConfirmManualFix(LayoutCandidate original, LayoutCandidate corrected, DateTimeOffset at,
        bool resynced = false, string? originApp = null)
    {
        if (!settings.IsLearningEnabled)
        {
            Reset();
            return FeedbackVerdict.Disabled;
        }

        if (!ValidPair(original, corrected))
            return FeedbackVerdict.ManualFix;

        if (pendingRevert is { } revert && Matches(original, revert.Original) && Within(at, revert.At, 15))
        {
            pendingRevert = null;
            exceptions.RemoveAutoLearned(original.Text);
            return FeedbackVerdict.RevertOfRevert;
        }

        if (pendingAuto is { } auto && Matches(original, auto.Corrected) && corrected.Language == auto.Original.Language &&
            Within(at, auto.At, 8))
        {
            pendingAuto = null;
            ApplyRevert(auto.Original, auto.Corrected, auto.WasLearned, at);
            return FeedbackVerdict.RevertOfAutoCorrection;
        }

        if (pendingManual is { } previous && original.Language == previous.Target &&
            corrected.Language == previous.Source && LearningVocabulary.Core(original, 1) == previous.Word &&
            Within(at, previous.At, 10))
        {
            pendingManual = null;
            manual.RevokeRecord(previous.Word, previous.Target);
            return FeedbackVerdict.ToggleOfManualFix;
        }

        RecordOutcome outcome = manual.RecordManualFix(corrected, original, at, resynced, originApp);
        if (outcome != RecordOutcome.Rejected && LearningVocabulary.Core(corrected, 2) is { } word)
            pendingManual = new ManualConfirmation(word, original.Language, corrected.Language, at);

        return FeedbackVerdict.ManualFix;
    }

    /// <summary>Применяет явную обратную связь для подтверждённого отмены авторизованного
    /// исправления.</summary>
    public bool ConfirmUndo(LayoutCandidate original, LayoutCandidate corrected, DateTimeOffset at)
    {
        Reset();
        if (!settings.IsLearningEnabled)
            return false;

        if (original.Language == corrected.Language && Enum.IsDefined(original.Language) &&
            !string.Equals(original.Text, corrected.Text, StringComparison.OrdinalIgnoreCase) &&
            LearningVocabulary.IsFeedbackPair(original.Text, corrected.Text))
        {
            string source = LanguageDetector.Core(original.Text) ?? original.Text;
            string target = LanguageDetector.Core(corrected.Text) ?? corrected.Text;
            return !string.Equals(source, target, StringComparison.OrdinalIgnoreCase) &&
                exceptions.LearnException(source, target);
        }

        if (!ValidPair(original, corrected))
            return false;

        bool wasLearned = LearningVocabulary.Core(corrected, 1) is { } core &&
            (manual.IsActive(core, corrected.Language) || frequency.IsPromoted(core, corrected.Language));
        return ApplyRevert(original, corrected, wasLearned, at);
    }

    /// <summary>Инвалидирует метки, принадлежащие вызывающему объекту, при подтверждённой отмене, независимо
    /// от согласия на обучение.</summary>
    public bool ConfirmUndo(LayoutCandidate original, LayoutCandidate corrected, DateTimeOffset at, DetectionContext context)
    {
        context.ResetContext();
        return ConfirmUndo(original, corrected, at);
    }

    private bool ApplyRevert(LayoutCandidate original, LayoutCandidate corrected, bool wasLearned, DateTimeOffset at)
    {
        if (wasLearned && LearningVocabulary.Core(corrected, 1) is { } core)
        {
            manual.Unlearn(core, corrected.Language);
            frequency.Unlearn(core, corrected.Language);
        }

        bool learned = exceptions.LearnException(original.Text, corrected.Text);
        if (learned)
            pendingRevert = new Revert(original, at);
        return learned;
    }

    public void Reset()
    {
        pendingAuto = null;
        pendingManual = null;
        pendingRevert = null;
    }

    private static bool Within(DateTimeOffset at, DateTimeOffset previous, int seconds) =>
        at >= previous && at - previous <= TimeSpan.FromSeconds(seconds);

    private static bool Matches(LayoutCandidate current, LayoutCandidate previous) =>
        current.Language == previous.Language && string.Equals(current.Text, previous.Text, StringComparison.OrdinalIgnoreCase);

    private static bool ValidPair(LayoutCandidate original, LayoutCandidate corrected) =>
        Enum.IsDefined(original.Language) && Enum.IsDefined(corrected.Language) && original.Language != corrected.Language &&
        LearningVocabulary.IsFeedbackPair(original.Text, corrected.Text);
}
