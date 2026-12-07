using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Personalization;

public enum BumpOutcome
{
    Rejected,
    Bumped,
    Promoted,
    Capped
}

/// <summary>Локальная строка управления словарем, без метаданных происхождения или времени.</summary>
public sealed record VocabularyRow(string Word, Language Language, int Count)
{
    public override string ToString() => nameof(VocabularyRow);
}

/// <summary>
/// Механизм C: подсчитывает только явные подтверждения авторизованного словаря.
/// Владелец предоставляет любое альтернативное чтение и сериализует операции и сохранения.
/// </summary>
public sealed class PersonalFrequencyStore
{
    public const int Capacity = 2000;
    private const int PromotionThreshold = 5;

    private sealed record Entry(
        [property: JsonRequired] string Word,
        [property: JsonRequired] Language Language,
        [property: JsonRequired] int Count,
        [property: JsonRequired] DateTimeOffset LastSeen,
        [property: JsonRequired] bool IsDictionaryWord);

    private readonly SwitcherSettings settings;
    private readonly LanguageDetector detector;
    private readonly LearnedWordsStore manual;
    private readonly LearningStorage<Entry> storage;
    private readonly Dictionary<(Language Language, string Word), Entry> entries;
    private bool dirty;

    public PersonalFrequencyStore(SwitcherSettings settings, IWordDictionary dictionary, LearnedWordsStore manual,
        string? path = null)
    {
        this.settings = settings;
        detector = new LanguageDetector(dictionary);
        this.manual = manual;
        storage = new LearningStorage<Entry>(path, "personalFrequency", ValidateEntries);
        entries = storage.Load().ToDictionary(entry => (entry.Language, entry.Word));
    }

    public int Count => entries.Count;

    /// <summary>
    /// Явное локальное управление словарем, включая ожидающие слова и во время
    /// отключения. Владелец сериализует это отсоединенное чтение с мутацией.
    /// Это не резервная копия или диагностическое представление.
    /// </summary>
    public ImmutableArray<VocabularyRow> GetLocalWords() => entries.Values
        .Select(entry => new VocabularyRow(entry.Word, entry.Language, entry.Count))
        .OrderByDescending(entry => entry.Count).ThenBy(entry => entry.Language)
        .ThenBy(entry => entry.Word, StringComparer.Ordinal).ToImmutableArray();

    /// <summary>
    /// Подтверждает одно подходящее слово. Null проекция означает, что вызывающая сторона не имеет
    /// альтернативной раскладки.
    /// Вызывающая сторона явно подтверждает Eligibility для участия в персонализации.
    /// </summary>
    public BumpOutcome Bump(LayoutCandidate word, LayoutCandidate? projection, DateTimeOffset at)
    {
        if (!settings.IsLearningEnabled || LearningVocabulary.Core(word, 3) is not { } core ||
            !detector.IsCleanReading(core, word.Language))
            return BumpOutcome.Rejected;

        if (projection is not null)
        {
            if (!LearningVocabulary.IsValidReading(projection) || projection.Language == word.Language)
                return BumpOutcome.Rejected;
            if (LearningVocabulary.Core(projection, 1) is { } alternative &&
                (detector.IsDictionaryWord(alternative, projection.Language) || manual.IsActive(alternative, projection.Language)))
                return BumpOutcome.Rejected;
        }

        bool isDictionaryWord = detector.IsDictionaryWord(core, word.Language);
        var key = (word.Language, core);
        if (!entries.TryGetValue(key, out var entry))
        {
            entries[key] = new Entry(core, word.Language, 1, at, isDictionaryWord);
            dirty = true;
            return LearningVocabulary.EnforceCap(entries, Capacity, item => item.Count, item => item.LastSeen)
                ? BumpOutcome.Capped : BumpOutcome.Bumped;
        }

        if (at < entry.LastSeen || entry.Count == int.MaxValue)
            return BumpOutcome.Rejected;

        entries[key] = entry with { Count = entry.Count + 1, LastSeen = at, IsDictionaryWord = isDictionaryWord };
        dirty = true;
        return entry.Count == PromotionThreshold - 1 ? BumpOutcome.Promoted : BumpOutcome.Bumped;
    }

    public bool IsPromoted(string word, Language language) =>
        settings.IsLearningEnabled && entries.TryGetValue((language, SwitcherSettings.NormalizeWord(word)), out var entry) &&
        entry.Count >= PromotionThreshold;

    public ImmutableHashSet<string> PromotedKeys(Language language) => GetPromoted(language, nonDictionaryOnly: false);

    public ImmutableHashSet<string> PromotedNonDictionaryKeys(Language language) => GetPromoted(language, nonDictionaryOnly: true);

    private ImmutableHashSet<string> GetPromoted(Language language, bool nonDictionaryOnly) =>
        settings.IsLearningEnabled
            ? entries.Values.Where(entry => entry.Language == language && entry.Count >= PromotionThreshold &&
                (!nonDictionaryOnly || !entry.IsDictionaryWord)).Select(entry => entry.Word)
                .ToImmutableHashSet(StringComparer.Ordinal)
            : ImmutableHashSet.Create<string>(StringComparer.Ordinal);

    public void Unlearn(string word, Language language) =>
        dirty |= entries.Remove((language, SwitcherSettings.NormalizeWord(word)));

    public void RemoveAll()
    {
        dirty |= entries.Count != 0;
        entries.Clear();
    }

    public void Save()
    {
        if (!dirty)
            return;

        storage.Save(entries.Values.Where(CanPersist)
            .OrderBy(entry => entry.Language).ThenBy(entry => entry.Word, StringComparer.Ordinal).ToArray());
        dirty = false;
    }

    public void DeleteLocalData()
    {
        storage.Delete();
        entries.Clear();
        dirty = false;
    }

    private static bool CanPersist(Entry entry) => entry.Count >= (entry.IsDictionaryWord ? 2 : 3);

    private void ValidateEntries(Entry[] entries)
    {
        if (entries.Length > Capacity ||
            entries.Any(entry => entry is null || !LearningVocabulary.IsValidWord(entry.Word, entry.Language, 3) ||
                !detector.IsCleanReading(entry.Word, entry.Language) ||
                !CanPersist(entry)) ||
            entries.Select(entry => (entry.Language, entry.Word)).Distinct().Count() != entries.Length)
            throw new InvalidDataException("Invalid personal frequency data.");
    }
}
