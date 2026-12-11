using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json.Serialization;

namespace Laywerty.Core.Settings;

public enum ThemePreference
{
    System,
    Light,
    Dark
}

public enum InterfaceLanguage
{
    System,
    Russian,
    English
}

/// <summary>
/// Локальные пользовательские настройки и явно сохранённые данные персонализации. Внутренний тестовый режим
/// включается независимо от настроек отдельных функций. Владелец общего экземпляра настроек сериализует его
/// изменения и сохранение.
/// </summary>
public sealed class SwitcherSettings
{
    // Параметр resumeAt принимается, чтобы файлы более ранних версий,
    // которые хранили срок окончания временной паузы, всё ещё загружались;
    // его значение игнорируется.
    [JsonConstructor]
    public SwitcherSettings(bool isAutoSwitchEnabled = true, DateTimeOffset? resumeAt = null)
    {
        IsAutoSwitchEnabled = isAutoSwitchEnabled;
    }

    [JsonRequired]
    public bool IsRuntimeEnabled { get; set; }
    [JsonRequired]
    public bool IsAutoStartEnabled { get; set; }

    [JsonRequired]
    public bool IsAutoSwitchEnabled { get; set; }

    /// <summary>
    /// Всегда null: временная пауза была удалена. Свойство остаётся в JSON-контракте,
    /// чтобы существующие файлы загружались, а записи здесь оставались читаемыми
    /// строгими читателями.
    /// </summary>
    [JsonRequired]
    [JsonInclude]
    public DateTimeOffset? ResumeAt { get; internal set; }

    [JsonRequired]
    public bool IsInstantCorrectionEnabled { get; set; } = true;
    public bool IsNumericCorrectionEnabled { get; set; } = true;
    public bool IsShortWordCorrectionEnabled { get; set; } = true;
    public bool IsStructuredCorrectionEnabled { get; set; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsTypoCorrectionEnabled { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseTechnicalVocabulary { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UseSpellingEvidence { get; set; }
    [JsonRequired]
    public bool IsSoundEnabled { get; set; } = true;
    [JsonRequired]
    public bool IsLayoutSoundEnabled { get; set; } = true;
    [JsonRequired]
    public string LayoutSoundName { get; set; } = "Pop";
    [JsonRequired]
    public bool IsYoficatorEnabled { get; set; }
    [JsonRequired]
    public bool IsSplitShiftEnabled { get; set; } = true;
    [JsonRequired]
    public bool IsPasteNoFormatEnabled { get; set; } = true;
    [JsonRequired]
    public bool IsSingleShiftEnabled { get; set; } = true;
    [JsonRequired]
    public bool IsDoubleShiftEnabled { get; set; } = true;
    [JsonRequired]
    public bool IsSmartCaseEnabled { get; set; }
    [JsonRequired]
    public bool IsVerboseLogEnabled { get; set; }
    [JsonRequired]
    public bool IsIslandInTerminalsEnabled { get; set; } = true;
    [JsonRequired]
    public bool IsLearningEnabled { get; set; } = true;
    [JsonRequired]
    public bool IsGameModeEnabled { get; set; } = true;
    [JsonRequired]
    public ThemePreference ThemePreference { get; set; } = ThemePreference.System;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public InterfaceLanguage InterfaceLanguage { get; set; }
    // Принимать коротковременное поле выбора интеграции из существующих предварительных версий.
    // Его значение не используется и опускается при следующем обычном сохранении.
    [JsonInclude]
    [JsonPropertyName("inputIntegration")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private string? LegacyInputIntegration
    {
        get => null;
        set
        {
            if (value is not ("tsf" or "background"))
                throw new System.Text.Json.JsonException("Invalid obsolete integration preference.");
        }
    }
    // Только выбор раскладки. Эта настройка никогда не даёт доступ к защищённому тексту.
    public bool IsManualLayoutInProtectedFieldsEnabled { get; set; }

    [JsonRequired]
    public bool UpdatesAutoCheck { get; set; }
    [JsonRequired]
    public bool UpdatesAutoInstall { get; set; }
    [JsonRequired]
    public bool UpdatesPromptSeen { get; set; }
    [JsonRequired]
    public DateTimeOffset? UpdatesLastCheckAt { get; set; }
    [JsonRequired]
    public DateTimeOffset? UpdatesLastFailureAt { get; set; }
    [JsonRequired]
    public long UpdatesLastSeenBuild { get; set; }
    // Канал выпусков для Windows предоставляется хостом, если он доступен.
    [JsonRequired]
    public string? UpdatesFeedUrl { get; set; }

    /// <summary>Предпочтительные идентификаторы раскладки платформы; платформа разрешает доступ к паре
    /// EN/RU.</summary>
    [JsonRequired]
    public string[] ActiveLayoutIds { get; set; } = [];
    [JsonRequired]
    public bool IsPerAppLayoutEnabled { get; set; }
    [JsonRequired]
    public Dictionary<string, ApplicationProfile> AppProfiles
    {
        get;
        set => field = CopyMap(value);
    } = new(StringComparer.Ordinal);
    [JsonRequired]
    public HashSet<string> WordExceptions
    {
        get;
        set => field = value is null ? null! : new(value, StringComparer.Ordinal);
    } = new(StringComparer.Ordinal);
    [JsonRequired]
    public Dictionary<string, string> AutoLearned
    {
        get;
        set => field = CopyMap(value);
    } = new(StringComparer.Ordinal);
    // Только чтение старых JSON-файлов: удалённые поля не участвуют в настройках.
    [JsonInclude]
    [JsonPropertyName("isSnippetExpansionEnabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private bool? RemovedSnippetExpansion { get => null; set { } }
    [JsonInclude]
    [JsonPropertyName("snippets")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private Dictionary<string, string>? RemovedSnippets { get => null; set { } }
    [JsonRequired]
    public Dictionary<string, string> ManualLayoutOverrides
    {
        get;
        set => field = CopyMap(value);
    } = new(StringComparer.Ordinal);
    [JsonRequired]
    public Dictionary<string, string> RememberedLayouts
    {
        get;
        set => field = CopyMap(value);
    } = new(StringComparer.Ordinal);
    /// <summary>Исключённые приложения в виде <see cref="AppIdentity"/>; недопустимые значения остаются
    /// видимыми для <see cref="Validate"/>.</summary>
    [JsonRequired]
    public ImmutableHashSet<string> GameModeDeniedApps
    {
        get;
        set => field = value is null ? null! :
            value.Select(id => AppIdentity.Normalize(id) ?? id).ToImmutableHashSet(StringComparer.Ordinal);
    } = ImmutableHashSet.Create<string>(StringComparer.Ordinal);
    [JsonRequired]
    public Statistics Statistics { get; set; } = new();

    /// <summary>Валидирует полный локальный снимок без изменения его. Ошибки не содержат пользовательского
    /// текста.</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(ThemePreference))
            throw new InvalidDataException("Invalid theme preference.");
        if (!Enum.IsDefined(InterfaceLanguage))
            throw new InvalidDataException("Invalid interface language.");
        if (!IsValidSoundName(LayoutSoundName))
            throw new InvalidDataException("Invalid layout sound name.");
        if (UpdatesLastSeenBuild < 0 || (UpdatesFeedUrl is not null && !IsValidIdentifier(UpdatesFeedUrl)))
            throw new InvalidDataException("Invalid update settings.");

        if (ActiveLayoutIds is null || ActiveLayoutIds.Length > 2 ||
            ActiveLayoutIds.Any(id => !IsValidIdentifier(id)) ||
            ActiveLayoutIds.Distinct(StringComparer.Ordinal).Count() != ActiveLayoutIds.Length)
            throw new InvalidDataException("Invalid active layout identifiers.");
        if (AppProfiles is null || AppProfiles.Any(entry =>
                !IsValidIdentifier(entry.Key) || entry.Value is null || entry.Value.IsEmpty ||
                !Enum.IsDefined(entry.Value.Mode)))
            throw new InvalidDataException("Invalid application profiles.");
        if (WordExceptions is null || WordExceptions.Any(word =>
                !ExceptionsService.IsValidException(word) || word != NormalizeWord(word)))
            throw new InvalidDataException("Invalid word exceptions.");
        if (AutoLearned is null || AutoLearned.Count > ExceptionsService.MaxAutoLearnedEntries ||
            AutoLearned.Any(entry => !ExceptionsService.IsValidLearnedPair(entry.Key, entry.Value) ||
                entry.Key != entry.Key.ToLowerInvariant() || entry.Value != entry.Value.ToLowerInvariant()))
            throw new InvalidDataException("Invalid learned exceptions.");
        ValidateLayoutMap(ManualLayoutOverrides);
        ValidateLayoutMap(RememberedLayouts);
        if (GameModeDeniedApps is null || GameModeDeniedApps.Any(id => !IsValidIdentifier(id)))
            throw new InvalidDataException("Invalid game mode denials.");
        if (Statistics is null || Statistics.AutoSwitchCount < 0 || Statistics.TypoFixCount < 0 ||
            Statistics.ShiftSwitchCount < 0 || Statistics.OptionSwitchCount < 0)
            throw new InvalidDataException("Invalid statistics.");
    }

    internal static string NormalizeWord(string word) => word.Trim().ToLowerInvariant();

    /// <summary>Валидирует произвольный идентификатор приложения или раскладки.</summary>
    public static bool IsValidIdentifier([NotNullWhen(true)] string? id) =>
        !string.IsNullOrWhiteSpace(id) && !id.Any(char.IsControl) && IsWellFormedText(id);

    /// <summary>Валидирует сохранённое имя звука раскладки.</summary>
    public static bool IsValidSoundName([NotNullWhen(true)] string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 100 &&
        !name.Contains('\0') && IsWellFormedText(name);

    // JSON-сериализация в противном случае молчаливо заменит U+FFFD для непарного суррогата.
    internal static bool IsWellFormedText(string value)
    {
        ReadOnlySpan<char> remaining = value.AsSpan();
        while (!remaining.IsEmpty)
        {
            if (Rune.DecodeFromUtf16(remaining, out _, out int consumed) != OperationStatus.Done)
                return false;

            remaining = remaining[consumed..];
        }
        return true;
    }

    // Замещающие карты владеют копией с тем же порядком семантики, что и новый
    // или десериализованный снимок настроек. Недопустимое содержание остаётся видимым для Validate.
    private static Dictionary<string, TValue> CopyMap<TValue>(Dictionary<string, TValue> value) =>
        value is null ? null! : new(value, StringComparer.Ordinal);

    private static void ValidateLayoutMap(Dictionary<string, string>? layouts)
    {
        if (layouts is null || layouts.Any(entry => !IsValidIdentifier(entry.Key) || !IsValidIdentifier(entry.Value)))
            throw new InvalidDataException("Invalid per-application layout identifiers.");
    }
}
