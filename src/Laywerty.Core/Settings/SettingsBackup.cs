using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Laywerty.Core.Personalization;
using Laywerty.Core.Detection;

namespace Laywerty.Core.Settings;

public enum BackupSource
{
    Windows,
    UpstreamV1
}

public enum BackupIdentifierKind
{
    AppProfile,
    ActiveLayout,
    ManualLayoutApplication,
    ManualLayout,
    RememberedLayoutApplication,
    RememberedLayout,
    LearnedWordOriginApp
}

/// <summary>Несовместимый идентификатор для отображения пользователю. Содержит данные пользователя; не
/// регистрируйте его.</summary>
public sealed class IncompatibleBackupIdentifier(BackupIdentifierKind kind, string identifier)
{
    public BackupIdentifierKind Kind { get; } = kind;
    public string Identifier { get; } = identifier;
}

public sealed class BackupImportResult
{
    internal BackupImportResult(BackupSource source, DateTimeOffset createdAt,
        ImmutableArray<IncompatibleBackupIdentifier> incompatibleIdentifiers)
    {
        Source = source;
        CreatedAt = createdAt;
        IncompatibleIdentifiers = incompatibleIdentifiers;
    }

    public BackupSource Source { get; }
    public DateTimeOffset CreatedAt { get; }
    public ImmutableArray<IncompatibleBackupIdentifier> IncompatibleIdentifiers { get; }
}

// Явный список разрешенных портативных настроек. Согласие, настройки обновления, содержимое диагностики,
// временное состояние и Mechanism C не представлены в этом формате.
internal sealed record SettingsBackup
{
    public required int FormatVersion { get; init; }
    public required string Platform { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required BackupPreferences Preferences { get; init; }
    public required string[] WordExceptions { get; init; }
    public required Dictionary<string, BackupProfile> AppProfiles { get; init; }
    public required Dictionary<string, string> AutoLearned { get; init; }
    [JsonInclude]
    [JsonPropertyName("snippets")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private Dictionary<string, string>? RemovedSnippets { get => null; init { } }
    public required bool PerAppLayoutEnabled { get; init; }
    public required Dictionary<string, string> ManualLayoutOverrides { get; init; }
    public required Dictionary<string, string> RememberedLayouts { get; init; }
    public required LearnedWordEntry[] LearnedWords { get; init; }
    public required bool LearningEnabled { get; init; }
    public required bool GameModeEnabled { get; init; }
    public required string[] GameModeDeniedApps { get; init; }
    public required DateTimeOffset? ResumeAt { get; init; }
    public required BackupStatistics Statistics { get; init; }

    internal static SettingsBackup Capture(SwitcherSettings settings, LearnedWordsSnapshot words, DateTimeOffset createdAt) =>
        new()
        {
            FormatVersion = SettingsBackupService.CurrentFormatVersion,
            Platform = "windows",
            CreatedAt = createdAt,
            Preferences = BackupPreferences.Capture(settings),
            WordExceptions = settings.WordExceptions.Order(StringComparer.Ordinal).ToArray(),
            AppProfiles = settings.AppProfiles.ToDictionary(pair => pair.Key,
                pair => new BackupProfile(pair.Value.BlockAutoSwitch, pair.Value.BlockInstantCorrection, pair.Value.BlockHotkeys)
                {
                    Mode = pair.Value.Mode
                },
                StringComparer.Ordinal),
            AutoLearned = settings.AutoLearned,
            PerAppLayoutEnabled = settings.IsPerAppLayoutEnabled,
            ManualLayoutOverrides = settings.ManualLayoutOverrides,
            RememberedLayouts = settings.RememberedLayouts,
            LearnedWords = words.Entries.ToArray(),
            LearningEnabled = settings.IsLearningEnabled,
            GameModeEnabled = settings.IsGameModeEnabled,
            GameModeDeniedApps = settings.GameModeDeniedApps.Order(StringComparer.Ordinal).ToArray(),
            // Таймер паузы был удален; поле остается для загрузки файлов более ранних версий.
            ResumeAt = null,
            Statistics = new BackupStatistics(settings.Statistics.FirstLaunchDate, settings.Statistics.AutoSwitchCount,
                settings.Statistics.TypoFixCount, settings.Statistics.ShiftSwitchCount, settings.Statistics.OptionSwitchCount)
        };

    // Вызывается только на экземпляре тестовых настроек или после проверки того же полного
    // проектирования. Сеттеры коллекций владеют своими копиями.
    internal void ApplyTo(SwitcherSettings destination, bool restoreStatistics = true)
    {
        Preferences.ApplyTo(destination);
        destination.ActiveLayoutIds = Preferences.ActiveLayoutIds.ToArray();
        destination.WordExceptions = WordExceptions.ToHashSet(StringComparer.Ordinal);
        destination.AppProfiles = AppProfiles.ToDictionary(pair => pair.Key, pair => pair.Value.ToProfile(), StringComparer.Ordinal);
        destination.AutoLearned = AutoLearned;
        destination.IsPerAppLayoutEnabled = PerAppLayoutEnabled;
        destination.ManualLayoutOverrides = ManualLayoutOverrides;
        destination.RememberedLayouts = RememberedLayouts;
        destination.IsLearningEnabled = LearningEnabled;
        destination.IsGameModeEnabled = GameModeEnabled;
        destination.GameModeDeniedApps = GameModeDeniedApps.ToImmutableHashSet(StringComparer.Ordinal);
        if (restoreStatistics)
            Statistics.RestoreTo(destination.Statistics);
    }
}

// Исходный формат v1 не содержит идентификатора платформы, использует секунды Unix и не включает некоторые
// настройки Windows. Отдельная схема выбрана намеренно.
internal sealed record UpstreamSettingsBackup
{
    public required int FormatVersion { get; init; }
    public required long CreatedAt { get; init; }
    public required BackupPreferences Preferences { get; init; }
    public required string[] WordExceptions { get; init; }
    public required Dictionary<string, BackupProfile> AppProfiles { get; init; }
    public required Dictionary<string, string> AutoLearned { get; init; }
    [JsonInclude]
    [JsonPropertyName("snippets")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private Dictionary<string, string>? RemovedSnippets { get => null; init { } }
    public required bool PerAppLayoutEnabled { get; init; }
    public required Dictionary<string, string> ManualLayoutOverrides { get; init; }
    public required Dictionary<string, string> RememberedLayouts { get; init; }
    public required UpstreamLearnedWord[] LearnedWords { get; init; }
}

internal sealed record BackupPreferences
{
    public required bool AutoSwitchEnabled { get; init; }
    public required bool SoundEnabled { get; init; }
    public required bool LayoutSoundEnabled { get; init; }
    public required string LayoutSoundName { get; init; }
    public required bool YoficatorEnabled { get; init; }
    public required bool SplitShiftEnabled { get; init; }
    public required bool PasteNoFormatEnabled { get; init; }
    public required bool SingleShiftEnabled { get; init; }
    public required bool DoubleShiftEnabled { get; init; }
    public required bool InstantCorrectionEnabled { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? NumericCorrectionEnabled { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShortWordCorrectionEnabled { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? StructuredCorrectionEnabled { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TypoCorrectionEnabled { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseTechnicalVocabulary { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseSpellingEvidence { get; init; }
    [JsonInclude]
    [JsonPropertyName("snippetExpansionEnabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    private bool? RemovedSnippetExpansion { get => null; init { } }
    public required bool SmartCaseEnabled { get; init; }
    public required bool VerboseLogEnabled { get; init; }
    // Необязательно в исходной версии v1; Windows v1 требует непустое логическое значение.
    public bool? IslandInTerminalsEnabled { get; init; }
    [JsonPropertyName("activeLayoutIDs")]
    public required string[] ActiveLayoutIds { get; init; }
    public required ThemePreference ThemePreference { get; init; }

    internal static BackupPreferences Capture(SwitcherSettings settings) => new()
    {
        AutoSwitchEnabled = settings.IsAutoSwitchEnabled,
        SoundEnabled = settings.IsSoundEnabled,
        LayoutSoundEnabled = settings.IsLayoutSoundEnabled,
        LayoutSoundName = settings.LayoutSoundName,
        YoficatorEnabled = settings.IsYoficatorEnabled,
        SplitShiftEnabled = settings.IsSplitShiftEnabled,
        PasteNoFormatEnabled = settings.IsPasteNoFormatEnabled,
        SingleShiftEnabled = settings.IsSingleShiftEnabled,
        DoubleShiftEnabled = settings.IsDoubleShiftEnabled,
        InstantCorrectionEnabled = settings.IsInstantCorrectionEnabled,
        NumericCorrectionEnabled = settings.IsNumericCorrectionEnabled,
        ShortWordCorrectionEnabled = settings.IsShortWordCorrectionEnabled,
        StructuredCorrectionEnabled = settings.IsStructuredCorrectionEnabled,
        TypoCorrectionEnabled = settings.IsTypoCorrectionEnabled ? true : null,
        UseTechnicalVocabulary = settings.UseTechnicalVocabulary ? true : null,
        UseSpellingEvidence = settings.UseSpellingEvidence ? true : null,
        SmartCaseEnabled = settings.IsSmartCaseEnabled,
        VerboseLogEnabled = settings.IsVerboseLogEnabled,
        IslandInTerminalsEnabled = settings.IsIslandInTerminalsEnabled,
        ActiveLayoutIds = settings.ActiveLayoutIds,
        ThemePreference = settings.ThemePreference
    };

    internal void ApplyTo(SwitcherSettings settings)
    {
        settings.IsAutoSwitchEnabled = AutoSwitchEnabled;
        settings.IsSoundEnabled = SoundEnabled;
        settings.IsLayoutSoundEnabled = LayoutSoundEnabled;
        settings.LayoutSoundName = LayoutSoundName;
        settings.IsYoficatorEnabled = YoficatorEnabled;
        settings.IsSplitShiftEnabled = SplitShiftEnabled;
        settings.IsPasteNoFormatEnabled = PasteNoFormatEnabled;
        settings.IsSingleShiftEnabled = SingleShiftEnabled;
        settings.IsDoubleShiftEnabled = DoubleShiftEnabled;
        settings.IsInstantCorrectionEnabled = InstantCorrectionEnabled;
        settings.IsNumericCorrectionEnabled = NumericCorrectionEnabled ?? settings.IsNumericCorrectionEnabled;
        settings.IsShortWordCorrectionEnabled = ShortWordCorrectionEnabled ?? settings.IsShortWordCorrectionEnabled;
        settings.IsStructuredCorrectionEnabled = StructuredCorrectionEnabled ?? settings.IsStructuredCorrectionEnabled;
        settings.IsTypoCorrectionEnabled = TypoCorrectionEnabled ?? false;
        settings.UseTechnicalVocabulary = UseTechnicalVocabulary ?? false;
        settings.UseSpellingEvidence = UseSpellingEvidence ?? false;
        settings.IsSmartCaseEnabled = SmartCaseEnabled;
        settings.IsVerboseLogEnabled = VerboseLogEnabled;
        settings.IsIslandInTerminalsEnabled = IslandInTerminalsEnabled!.Value;
        settings.ThemePreference = ThemePreference;
    }
}

// Специальные проекции также отклоняют производные/вычисленные свойства локальных моделей.
internal sealed record BackupProfile(
    [property: JsonRequired] bool BlockAutoSwitch,
    [property: JsonRequired] bool BlockInstantCorrection,
    [property: JsonRequired] bool BlockHotkeys)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public CorrectionMode Mode { get; init; } = CorrectionMode.Inherit;

    internal ApplicationProfile ToProfile() => new(BlockAutoSwitch, BlockInstantCorrection, BlockHotkeys) { Mode = Mode };
}

internal sealed record BackupStatistics(
    [property: JsonRequired] DateTimeOffset? FirstLaunchDate,
    [property: JsonRequired] long AutoSwitchCount,
    [property: JsonRequired] long TypoFixCount,
    [property: JsonRequired] long ShiftSwitchCount,
    [property: JsonRequired] long OptionSwitchCount)
{
    internal void RestoreTo(Statistics destination)
    {
        destination.FirstLaunchDate = FirstLaunchDate;
        destination.AutoSwitchCount = AutoSwitchCount;
        destination.TypoFixCount = TypoFixCount;
        destination.ShiftSwitchCount = ShiftSwitchCount;
        destination.OptionSwitchCount = OptionSwitchCount;
    }
}

internal sealed record UpstreamLearnedWord
{
    public required string Lang { get; init; }
    public required string Word { get; init; }
    public required int Count { get; init; }
    public required long FirstConfirmed { get; init; }
    public required long LastConfirmed { get; init; }
    public string? OriginApp { get; init; }
    public long? PromotedAt { get; init; }
}
