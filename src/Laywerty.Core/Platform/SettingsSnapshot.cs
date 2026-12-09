using System.Collections.Immutable;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;

namespace Laywerty.Core.Platform;

/// <summary>Отсоединенные агрегатные статистики для локального представления.</summary>
public sealed class StatisticsSnapshot(Statistics statistics)
{
    public DateTimeOffset? FirstLaunchDate { get; } = statistics.FirstLaunchDate;
    public long AutoSwitchCount { get; } = statistics.AutoSwitchCount;
    public long TypoFixCount { get; } = statistics.TypoFixCount;
    public long ShiftSwitchCount { get; } = statistics.ShiftSwitchCount;
    public long OptionSwitchCount { get; } = statistics.OptionSwitchCount;
    public long AutoSwitchHours { get; } = statistics.AutoSwitchHours;
    public long TypoFixHours { get; } = statistics.TypoFixHours;
    public long ShiftHours { get; } = statistics.ShiftHours;
    public long OptionHours { get; } = statistics.OptionHours;
}

/// <summary>Слово личного словаря с отдельными счётчиками подтверждений по источникам.</summary>
public sealed record DictionaryWordRow(string Word, Language Language, int ManualCount, int AutomaticCount)
{
    public override string ToString() => nameof(DictionaryWordRow);
}

/// <summary>
/// Независимый локальный снимок для интерфейса, полученный под блокировкой сериализации владельца. Словарь и
/// идентификаторы — пользовательские данные только для явного отображения; этот тип нельзя использовать для
/// экспорта, диагностики или журналирования.
/// </summary>
public sealed class SettingsSnapshot(
    SwitcherSettings settings, LearnedWordsStore manual, PersonalFrequencyStore personal,
    bool isEnglishTypoCorrectionAvailable = false, bool isRussianTypoCorrectionAvailable = false,
    bool isTechnicalVocabularyAvailable = false)
{
    public bool IsAutoStartEnabled { get; } = settings.IsAutoStartEnabled;
    public bool IsAutoSwitchEnabled { get; } = settings.IsAutoSwitchEnabled;
    public bool IsInstantCorrectionEnabled { get; } = settings.IsInstantCorrectionEnabled;
    public bool IsNumericCorrectionEnabled { get; } = settings.IsNumericCorrectionEnabled;
    public bool IsShortWordCorrectionEnabled { get; } = settings.IsShortWordCorrectionEnabled;
    public bool IsStructuredCorrectionEnabled { get; } = settings.IsStructuredCorrectionEnabled;
    public bool IsTypoCorrectionEnabled { get; } = settings.IsTypoCorrectionEnabled;
    public bool UseTechnicalVocabulary { get; } = settings.UseTechnicalVocabulary;
    public bool IsTechnicalVocabularyAvailable { get; } = isTechnicalVocabularyAvailable;
    public bool IsLearningEnabled { get; } = settings.IsLearningEnabled;
    public bool IsEnglishTypoCorrectionAvailable { get; } = isEnglishTypoCorrectionAvailable;
    public bool IsRussianTypoCorrectionAvailable { get; } = isRussianTypoCorrectionAvailable;
    public bool IsSoundEnabled { get; } = settings.IsSoundEnabled;
    public string LayoutSoundName { get; } = settings.LayoutSoundName;
    public bool IsYoficatorEnabled { get; } = settings.IsYoficatorEnabled;
    public bool IsSplitShiftEnabled { get; } = settings.IsSplitShiftEnabled;
    public bool IsSingleShiftEnabled { get; } = settings.IsSingleShiftEnabled;
    public bool IsDoubleShiftEnabled { get; } = settings.IsDoubleShiftEnabled;
    public bool IsSmartCaseEnabled { get; } = settings.IsSmartCaseEnabled;
    public ThemePreference ThemePreference { get; } = settings.ThemePreference;
    public InterfaceLanguage InterfaceLanguage { get; } = settings.InterfaceLanguage;
    public bool UpdatesAutoCheck { get; } = settings.UpdatesAutoCheck;
    public bool UpdatesAutoInstall { get; } = settings.UpdatesAutoInstall;
    public DateTimeOffset? UpdatesLastCheckAt { get; } = settings.UpdatesLastCheckAt;
    public DateTimeOffset? UpdatesLastFailureAt { get; } = settings.UpdatesLastFailureAt;
    public ImmutableArray<string> ActiveLayoutIds { get; } = settings.ActiveLayoutIds.ToImmutableArray();
    public ImmutableHashSet<string> WordExceptions { get; } =
        settings.WordExceptions.ToImmutableHashSet(StringComparer.Ordinal);
    public ImmutableDictionary<string, string> AutoLearned { get; } =
        settings.AutoLearned.ToImmutableDictionary(StringComparer.Ordinal);
    public ImmutableHashSet<string> GameModeDeniedApps { get; } = settings.GameModeDeniedApps;
    public StatisticsSnapshot Statistics { get; } = new(settings.Statistics);
    public ImmutableArray<DictionaryWordRow> Vocabulary { get; } = manual.GetSnapshot().Entries
        .Select(entry => new DictionaryWordRow(entry.Word, entry.Language, entry.Count, 0))
        .Concat(personal.GetLocalWords().Select(entry => new DictionaryWordRow(entry.Word, entry.Language, 0, entry.Count)))
        .GroupBy(entry => (entry.Word, entry.Language))
        .Select(group => new DictionaryWordRow(group.Key.Word, group.Key.Language,
            group.Sum(entry => entry.ManualCount), group.Sum(entry => entry.AutomaticCount)))
        .OrderBy(entry => entry.Word, StringComparer.Ordinal).ThenBy(entry => entry.Language)
        .ToImmutableArray();
}
