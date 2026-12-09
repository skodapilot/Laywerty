using System.Collections.Immutable;

namespace Laywerty.Core.Detection;

/// <summary>Фактический язык и статус коррекции выданного слова.</summary>
public readonly record struct ContextSlot(Language Language, bool Corrected);

/// <summary>Явный контекст оценки, принадлежащий вызывающей стороне, и кольцо острова, независимые от оценки
/// детектора.</summary>
public sealed class DetectionContext
{
    private const int Capacity = 3;

    public Language? PreviousLanguage { get; private set; }
    /// <summary>Неизменяемый снимок последних трёх выданных слов, свежайшее последним.</summary>
    public ImmutableArray<ContextSlot> ContextSlots { get; private set; } = [];
    /// <summary>Монотонный счётчик записи колец, включая замены, но не сбросы.</summary>
    public int RingWriteCount { get; private set; }

    /// <summary>
    /// Применить результат обнаружения границ. Язык оценки может отличаться от фактического выдачи,
    /// поэтому записывайте каждый независимо. Для принудительного преобразования или других вызовов,
    /// которые не выдают так, как предсказано, передайте false и явно укажите выдачу.
    /// </summary>
    public void RecordDetection(DetectionResult result, bool recordLanding = true)
    {
        PreviousLanguage = result.ContextLanguage;
        if (recordLanding)
            RecordLandedWord(result.TargetLanguage, result.ShouldSwitch, replacingLast: false);
    }

    /// <summary>Записать фактическую выдачу, заменяя последнее место, если это слово уже было
    /// записано.</summary>
    public void RecordLandedWord(Language language, bool corrected, bool replacingLast)
    {
        var slot = new ContextSlot(language, corrected);
        if (replacingLast && !ContextSlots.IsEmpty)
            ContextSlots = ContextSlots.SetItem(ContextSlots.Length - 1, slot);
        else
        {
            if (ContextSlots.Length == Capacity)
                ContextSlots = ContextSlots.RemoveAt(0);
            ContextSlots = ContextSlots.Add(slot);
        }
        RingWriteCount++;
    }

    public void ResetContext()
    {
        PreviousLanguage = null;
        ContextSlots = [];
    }

    /// <summary>Захватить текущий контекст оценки и, только при включении, существующие метки
    /// выдачи.</summary>
    public DetectionRequest ApplyTo(DetectionRequest request, bool includeRecentContext = false) =>
        request with
        {
            PreviousLanguage = PreviousLanguage,
            RecentContext = includeRecentContext ? ContextSlots : []
        };

    // Конфликтующая или исправленная метка не может усилить действующую.
    // Даже три единогласных метки добавляют максимум десяти баллов осторожности.
    internal static int IncumbentBias(DetectionRequest request)
    {
        var slots = request.RecentContext;
        if (slots.IsDefaultOrEmpty || slots.Length > Capacity ||
            request.Region != TextRegion.Prose || request.IsTerminal ||
            CodeTokenPolicy.IsProtected(request.Current.Text, request.TechnicalVocabulary) ||
            CodeTokenPolicy.IsProtected(request.Alternative.Text, request.TechnicalVocabulary))
            return 0;

        foreach (var slot in slots)
            if (slot.Corrected || slot.Language != request.Current.Language)
                return 0;

        return Math.Min(10, slots.Length * 5);
    }

    /// <summary>Изменить смещение оценки без перезаписи доказательств выданных слов.</summary>
    public void SetContextLanguage(Language language) => PreviousLanguage = language;
}
