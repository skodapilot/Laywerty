using System.Globalization;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Personalization;

/// <summary>
/// Явная обратная связь по одному авторизованному исправлению. Вызывающий объект предоставляет завершённое
/// количество удалений и полное заменяемое слово.
/// </summary>
public sealed class AutoLearnTracker(SwitcherSettings settings)
{
    private sealed record Correction(string Original, string Corrected, int Length);
    private readonly ExceptionsService exceptions = new(settings);
    private Correction? pending;

    public void RecordCorrection(string original, string corrected, string? trailing)
    {
        pending = null;
        if (!settings.IsLearningEnabled || !LearningVocabulary.IsFeedbackPair(original, corrected) ||
            (trailing is not null && (!SwitcherSettings.IsWellFormedText(trailing) || trailing.Contains('\0'))))
            return;

        pending = new Correction(original, corrected,
            new StringInfo(corrected).LengthInTextElements + new StringInfo(trailing ?? "").LengthInTextElements);
    }

    /// <summary>
    /// Подтверждает полное удаление, за которым следует точное повторное ввода и пробел. Другая правка или
    /// частичное удаление отменяет транзакцию.
    /// </summary>
    public bool ConfirmRetype(int removed, string word, string? trailing)
    {
        var correction = pending;
        pending = null;
        return settings.IsLearningEnabled && correction is not null && removed == correction.Length &&
            trailing == " " && string.Equals(word, correction.Original, StringComparison.OrdinalIgnoreCase) &&
            exceptions.LearnException(correction.Original, correction.Corrected);
    }

    public void Cancel() => pending = null;
}
