namespace Laywerty.Core.Detection;

public sealed record DetectionResult(bool ShouldSwitch, Language TargetLanguage, string Replacement)
{
    /// <summary>
    /// Следующий контекст оценки от источника, даже если затвор не позволил переключиться.
    /// Вызывающая сторона решает, сохранять ли его; детектор не имеет изменяемого контекста.
    /// Оценка мгновенного режима всегда возвращает предыдущий язык запроса без изменений.
    /// </summary>
    public Language? ContextLanguage { get; init; }

    /// <summary>Причина немедленного отказа, если доступна. Значения, короче минимальной длины, не имеют
    /// причины.</summary>
    public InstantSilenceReason? SilenceReason { get; init; }

    /// <summary>Сработало ли мгновенное исправление через активный механизм обучения слову.</summary>
    public bool WasLearned { get; init; }
}
