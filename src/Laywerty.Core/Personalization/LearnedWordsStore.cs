using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Personalization;

public enum RecordOutcome
{
    Rejected,
    Recorded,
    Promoted,
    Capped
}

public sealed record LearnedWordEntry(
    [property: JsonRequired] string Word,
    [property: JsonRequired] Language Language,
    [property: JsonRequired] int Count,
    [property: JsonRequired] DateTimeOffset FirstConfirmed,
    [property: JsonRequired] DateTimeOffset LastConfirmed,
    [property: JsonRequired] string? OriginApp,
    [property: JsonRequired] DateTimeOffset? PromotedAt);

/// <summary>Проверенный, отсоединённый снимок Mechanism A, включая ожидающие подтверждения.</summary>
public sealed class LearnedWordsSnapshot
{
    public ImmutableArray<LearnedWordEntry> Entries { get; }

    public LearnedWordsSnapshot(IEnumerable<LearnedWordEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        Entries = entries.Take(LearnedWordsStore.Capacity + 1).ToImmutableArray();
        if (Entries.Length > LearnedWordsStore.Capacity ||
            Entries.Any(entry => !LearnedWordsStore.IsValidEntry(entry)) ||
            Entries.Select(entry => (entry.Language, entry.Word)).Distinct().Count() != Entries.Length)
            throw new InvalidDataException("Invalid learned word snapshot.");
    }
}

/// <summary>Отсоединённые наборы, подходящие для соответствующих полей DetectionRequest.</summary>
public sealed class LearningEvidence
{
    internal LearningEvidence(ImmutableDictionary<Language, IReadOnlySet<string>> learnedWords,
        ImmutableDictionary<Language, IReadOnlySet<string>> instantLearnedWords,
        ImmutableDictionary<string, string> learnedExceptions)
    {
        LearnedWords = learnedWords;
        InstantLearnedWords = instantLearnedWords;
        LearnedExceptions = learnedExceptions;
    }

    public ImmutableDictionary<Language, IReadOnlySet<string>> LearnedWords { get; }
    public ImmutableDictionary<Language, IReadOnlySet<string>> InstantLearnedWords { get; }
    public ImmutableDictionary<string, string> LearnedExceptions { get; }
}

/// <summary>
/// Mechanism A: явное, авторизованное подтверждение словаря. Владелец
/// последовательно сериализует операции и сохраняет, а также предоставляет оба отсчёта и время.
/// </summary>
public sealed class LearnedWordsStore
{
    public const int Capacity = 300;
    private static readonly TimeSpan PromotionWindow = TimeSpan.FromDays(30);

    private readonly SwitcherSettings settings;
    private readonly LanguageDetector detector;
    private readonly LearningStorage<LearnedWordEntry> storage;
    private Dictionary<(Language Language, string Word), LearnedWordEntry> entries;
    private bool dirty;

    public LearnedWordsStore(SwitcherSettings settings, IWordDictionary dictionary, string? path = null)
    {
        this.settings = settings;
        detector = new LanguageDetector(dictionary);
        storage = new LearningStorage<LearnedWordEntry>(path, "learnedWords",
            items => _ = new LearnedWordsSnapshot(items));
        entries = storage.Load().ToDictionary(entry => (entry.Language, entry.Word));
    }

    /// <summary>Записывает одно подтверждённое исправление; оба отсчёта должны быть предоставлены вызывающим
    /// объектом.</summary>
    public RecordOutcome RecordManualFix(LayoutCandidate corrected, LayoutCandidate original, DateTimeOffset at,
        bool resynced = false, string? originApp = null)
    {
        string? word = NormalizedLearnableCore(corrected, original, resynced);
        if (word is null || (originApp is not null && !SwitcherSettings.IsValidIdentifier(originApp)))
            return RecordOutcome.Rejected;

        var key = (corrected.Language, word);
        if (!entries.TryGetValue(key, out var entry))
        {
            entries[key] = new LearnedWordEntry(word, corrected.Language, 1, at, at, originApp, null);
            dirty = true;
            return LearningVocabulary.EnforceCap(entries, Capacity, item => item.Count, item => item.LastConfirmed)
                ? RecordOutcome.Capped : RecordOutcome.Recorded;
        }

        if (at < entry.LastConfirmed || entry.Count == int.MaxValue)
            return RecordOutcome.Rejected;

        // Устаревшие записи без метки времени продвижения были активны по старому правилу окна.
        DateTimeOffset? promotedAt = entry.PromotedAt;
        if (promotedAt is null && IsEntryActive(entry))
            promotedAt = entry.LastConfirmed;

        if (promotedAt is null && at - entry.FirstConfirmed > PromotionWindow)
        {
            entries[key] = new LearnedWordEntry(word, corrected.Language, 1, at, at, originApp, null);
            dirty = true;
            return RecordOutcome.Recorded;
        }

        entries[key] = entry with
        {
            Count = entry.Count + 1,
            LastConfirmed = at,
            OriginApp = originApp,
            PromotedAt = promotedAt ?? at
        };
        dirty = true;
        return !IsEntryActive(entry) ? RecordOutcome.Promoted : RecordOutcome.Recorded;
    }

    /// <summary>Чистая проверка на соответствие явным отсчётам с учётом предпочтений обучения
    /// владельца.</summary>
    public string? NormalizedLearnableCore(LayoutCandidate corrected, LayoutCandidate original, bool resynced = false)
    {
        if (!settings.IsLearningEnabled || resynced ||
            !LearningVocabulary.IsValidReading(original) || corrected.Language == original.Language ||
            LearningVocabulary.Core(corrected, 2) is not { } core ||
            LanguageDetector.IsReservedForDisambiguation(core, corrected.Language))
            return null;

        if (LanguageDetector.TextLength(core) == 2 &&
            (LearningVocabulary.Core(original, 1) is not { } own ||
             detector.IsDictionaryWord(own, original.Language)))
            return null;

        return core;
    }

    public void RevokeRecord(string word, Language language)
    {
        var key = (language, SwitcherSettings.NormalizeWord(word));
        if (!entries.TryGetValue(key, out var entry))
            return;

        if (entry.Count == 1)
            entries.Remove(key);
        else
            entries[key] = entry with { Count = entry.Count - 1, PromotedAt = entry.Count == 2 ? null : entry.PromotedAt };
        dirty = true;
    }

    public void Unlearn(string word, Language language) =>
        dirty |= entries.Remove((language, SwitcherSettings.NormalizeWord(word)));

    public void RemoveAll()
    {
        dirty |= entries.Count != 0;
        entries.Clear();
    }

    public bool IsActive(string word, Language language) =>
        settings.IsLearningEnabled && entries.TryGetValue((language, SwitcherSettings.NormalizeWord(word)), out var entry) &&
        IsEntryActive(entry);

    public ImmutableHashSet<string> ActiveKeys(Language language) =>
        settings.IsLearningEnabled
            ? entries.Values.Where(entry => entry.Language == language && IsEntryActive(entry))
                .Select(entry => entry.Word).ToImmutableHashSet(StringComparer.Ordinal)
            : ImmutableHashSet.Create<string>(StringComparer.Ordinal);

    public LearningEvidence GetEvidence(PersonalFrequencyStore frequency)
    {
        var exceptions = settings.IsLearningEnabled
            ? settings.AutoLearned.ToImmutableDictionary(StringComparer.Ordinal)
            : ImmutableDictionary.Create<string, string>(StringComparer.Ordinal);
        var instant = ImmutableDictionary.CreateBuilder<Language, IReadOnlySet<string>>();
        var boundary = ImmutableDictionary.CreateBuilder<Language, IReadOnlySet<string>>();
        foreach (var language in Enum.GetValues<Language>())
        {
            var active = ActiveKeys(language);
            instant[language] = active;
            boundary[language] = settings.IsLearningEnabled
                ? active.Union(frequency.PromotedNonDictionaryKeys(language).Where(word => !exceptions.ContainsKey(word)))
                : active;
        }

        return new LearningEvidence(boundary.ToImmutable(), instant.ToImmutable(), exceptions);
    }

    /// <summary>Явный экспорт авторизованного словаря, даже если обучение приостановлено.</summary>
    public LearnedWordsSnapshot GetSnapshot() => new(entries.Values
        .OrderBy(entry => entry.Language).ThenBy(entry => entry.Word, StringComparer.Ordinal));

    /// <summary>
    /// Явно восстанавливает авторизованный словарь независимо от настроек обучения.
    /// Не включает обучение, повторное подтверждение или запись на диск.
    /// </summary>
    public bool RestoreSnapshot(LearnedWordsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        entries = snapshot.Entries.ToDictionary(entry => (entry.Language, entry.Word));
        dirty = true;
        return true;
    }

    public void Save()
    {
        if (!dirty)
            return;

        storage.Save(GetSnapshot().Entries.ToArray());
        dirty = false;
    }

    /// <summary>Явно удаляет локальный файл и словарь в памяти, даже если он отключен.</summary>
    public void DeleteLocalData()
    {
        storage.Delete();
        entries.Clear();
        dirty = false;
    }

    internal static bool IsValidEntry(LearnedWordEntry? entry) =>
        entry is not null && LearningVocabulary.IsValidWord(entry.Word, entry.Language, 2) &&
        !LanguageDetector.IsReservedForDisambiguation(entry.Word, entry.Language) &&
        entry.Count >= 1 && entry.FirstConfirmed <= entry.LastConfirmed &&
        (entry.OriginApp is null || SwitcherSettings.IsValidIdentifier(entry.OriginApp)) &&
        (entry.PromotedAt is { } promoted
            ? entry.Count >= 2 && entry.FirstConfirmed <= promoted && promoted <= entry.LastConfirmed &&
                promoted - entry.FirstConfirmed <= PromotionWindow
            : entry.Count == 1 || entry.LastConfirmed - entry.FirstConfirmed <= PromotionWindow);

    private static bool IsEntryActive(LearnedWordEntry entry) =>
        entry.Count >= 2 &&
        (entry.PromotedAt is not null || entry.LastConfirmed - entry.FirstConfirmed <= PromotionWindow);
}

internal static class LearningVocabulary
{
    internal static string? Core(LayoutCandidate candidate, int minimumLength)
    {
        if (!IsValidReading(candidate))
            return null;

        string? core = LanguageDetector.Core(candidate.Text)?.ToLowerInvariant();
        return IsValidWord(core, candidate.Language, minimumLength) ? core : null;
    }

    internal static bool IsValidReading(LayoutCandidate candidate) =>
        Enum.IsDefined(candidate.Language) && IsSingleToken(candidate.Text);

    private static bool IsSingleToken(string? word) =>
        !string.IsNullOrEmpty(word) && SwitcherSettings.IsWellFormedText(word) &&
        !word.Any(character => char.IsWhiteSpace(character) || char.IsControl(character));

    // Исправление должно включать слово-носитель чтения как минимум с одной стороны.
    // Его контрагент может содержать пунктуацию между буквами или не иметь буквенного ядра.
    internal static bool IsFeedbackPair(string original, string corrected) =>
        ExceptionsService.IsValidLearnedPair(original, corrected) &&
        IsFeedbackToken(original) && IsFeedbackToken(corrected) &&
        (HasWordCore(original) || HasWordCore(corrected));

    private static bool IsFeedbackToken(string word) =>
        IsSingleToken(word) && !LanguageDetector.IsMixedScript(word);

    private static bool HasWordCore(string word) =>
        LanguageDetector.Core(word) is { } core && core.EnumerateRunes().All(Rune.IsLetter);

    internal static bool IsValidWord(string? word, Language language, int minimumLength) =>
        Enum.IsDefined(language) && word is not null && SwitcherSettings.IsWellFormedText(word) &&
        word == SwitcherSettings.NormalizeWord(word) &&
        new StringInfo(word).LengthInTextElements >= minimumLength &&
        word.EnumerateRunes().All(Rune.IsLetter) && !LanguageDetector.IsMixedScript(word);

    internal static bool EnforceCap<T>(Dictionary<(Language, string), T> entries, int cap,
        Func<T, int> count, Func<T, DateTimeOffset> lastConfirmed)
    {
        if (entries.Count <= cap)
            return false;

        var victim = entries.OrderBy(pair => count(pair.Value) != 1)
            .ThenBy(pair => lastConfirmed(pair.Value))
            .ThenBy(pair => pair.Key.Item1)
            .ThenBy(pair => pair.Key.Item2, StringComparer.Ordinal).First();
        entries.Remove(victim.Key);
        return true;
    }
}

/// <summary>Строгие, отдельные локальные файлы; замена в той же директории сохраняет предыдущий файл при
/// сбое.</summary>
internal sealed class LearningStorage<T>
{
    private const int FormatVersion = 1;
    private sealed record Document(
        [property: JsonRequired] int FormatVersion,
        [property: JsonRequired] string StoreKind,
        [property: JsonRequired] T[] Entries);

    private sealed class TimestampConverter : JsonConverter<DateTimeOffset>
    {
        public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException("Invalid timestamp.");

            string timestamp = reader.GetString()!;
            if (timestamp.Length <= 11 || timestamp[10] != 'T' ||
                (!timestamp.EndsWith('Z') && !timestamp.AsSpan(11).ContainsAny('+', '-')) ||
                !reader.TryGetDateTimeOffset(out DateTimeOffset result))
                throw new JsonException("Invalid timestamp or missing UTC offset.");

            return result;
        }

        public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value);
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        Converters = { new TimestampConverter() }
    };

    private readonly string? path;
    private readonly string storeKind;
    private readonly Action<T[]> validate;

    internal LearningStorage(string? path, string storeKind, Action<T[]> validate)
    {
        this.path = path is null ? null : Path.GetFullPath(path);
        this.storeKind = storeKind;
        this.validate = validate;
    }

    internal T[] Load()
    {
        if (path is null)
            return [];

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("formatVersion", out var version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number))
                throw new InvalidDataException("Invalid learning document version.");
            if (number != FormatVersion)
                throw new NotSupportedException("Unsupported learning document version.");

            var document = root.Deserialize<Document>(JsonOptions);
            if (document is null || document.StoreKind != storeKind || document.Entries is null)
                throw new InvalidDataException("Invalid learning document.");
            validate(document.Entries);
            return document.Entries;
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // Исключения JSON могут включать значения и имена полей, созданные пользователем.
            throw new InvalidDataException("Invalid learning document JSON or fields.");
        }
    }

    internal void Save(T[] entries)
    {
        if (path is null)
            return;

        validate(entries);
        Load(); // Никогда не перезаписывайте неподдерживаемый или поврежденный документ.
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(directory, $"{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                JsonSerializer.Serialize(stream, new Document(FormatVersion, storeKind, entries), JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite: true);
            created = false;
        }
        finally
        {
            if (created)
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    // Сохраните оригинальную ошибку сохранения.
                }
            }
        }
    }

    internal void Delete()
    {
        if (path is null)
            return;

        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
            // Файл уже отсутствует.
        }
    }
}
