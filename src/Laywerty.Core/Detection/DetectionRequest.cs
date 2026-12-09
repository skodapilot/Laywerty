using System.Collections.Immutable;
using Laywerty.Core.Dictionaries;

namespace Laywerty.Core.Detection;

/// <summary>
/// Буквальное отображение того же ввода в одной из двух активных раскладок.</summary>
public sealed record LayoutCandidate(string Text, Language Language)
{
    /// <summary>
    /// Опциональное явное отображение после удаления завершающих клавиш, которые создали
    /// небуквы в текущей раскладке. Требуется, если чтения не выровнены по одному грамму на клавишу.
    /// Детектор добавляет оригинальный хвост на экране.
    /// </summary>
    public string? TextWithoutTrailingKeys { get; init; }
}

public sealed record DetectionRequest(
    LayoutCandidate Current,
    LayoutCandidate Alternative,
    Language? PreviousLanguage,
    bool IsTerminal = false)
{
    public CorrectionMode Mode { get; init; } = CorrectionMode.Inherit;
    public TextRegion Region { get; init; } = TextRegion.Unknown;

    /// <summary>Опциональные экспериментальные пороги для автоматического определения направления
    /// раскладки.</summary>
    public DetectionThresholds? Thresholds { get; init; }

    /// <summary>
    /// Метки выдачи только по языку (до трёх, свежайшие последними).
    /// Предоставьте новый снимок из текущего документа; очистите после изменений контекста или
    /// подтверждённого отмены.
    /// </summary>
    public ImmutableArray<ContextSlot> RecentContext { get; init; } = [];

    /// <summary>Фактическое состояние Shift первой клавиши, или null для вывода его из заглавных
    /// букв.</summary>
    public bool? FirstKeyShifted { get; init; }

    /// <summary>Является ли альтернатива перед текущей раскладкой в порядке активных раскладок.</summary>
    public bool AlternativeFirst { get; init; }

    /// <summary>
    /// Разрешить выравнивание по граммам, когда границы физических единиц неизвестны.
    /// Вызывающие с явными единицами отключают вывод и предоставляют поддерживаемые разобранные чтения.
    /// </summary>
    public bool AllowInferredTrailingKeyPeeling { get; init; } = true;

    /// <summary>Доказательства только по границам: активная Механизм A и продвинутые Механизмы C в нижнем
    /// регистре, объединённые по языку.</summary>
    public IReadOnlyDictionary<Language, IReadOnlySet<string>>? LearnedWords { get; init; }

    /// <summary>Опциональное дополнительное точное слово и текущий токен доказательства защиты на границах
    /// завершённых слов.</summary>
    public TechnicalVocabulary? TechnicalVocabulary { get; init; }

    /// <summary>Опциональные явные доказательства завершённого слова в виде текста; никогда не используется
    /// для мгновенного или ручного преобразования.</summary>
    public SpellingEvidence? SpellingEvidence { get; init; }

    /// <summary>
    /// Физическое количество буферизованных нажатий клавиш для мгновенной коррекции. Когда недоступно,
    /// оценка мгновенно возвращается к количеству граммов текущего чтения.
    /// </summary>
    public int? BufferedKeyCount { get; init; }

    /// <summary>Только активные слова Механизма A в нижнем регистре, по языку, для обхода мгновенного
    /// режима.</summary>
    public IReadOnlyDictionary<Language, IReadOnlySet<string>>? InstantLearnedWords { get; init; }
}
