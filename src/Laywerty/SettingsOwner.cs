using Laywerty.Core;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Platform;
using Laywerty.Core.Settings;
using Laywerty.Windows.SystemInput;

namespace Laywerty;

/// <summary>Владелец настроек и локальных хранилищ приложения.</summary>
internal sealed class SettingsOwner : ISettingsOwner
{
    private readonly SwitcherSettings settings;
    private SystemInputSnapshot publishedInput;
    private readonly SettingsStore? settingsStore;
    private readonly LearnedWordsStore learnedWords;
    private readonly PersonalFrequencyStore frequency;
    private readonly IWordDictionary dictionary;
    private readonly TimeProvider clock;
    private readonly LanguageDetector detector;
    private readonly InstantCorrectionAnalyzer instant;
    private readonly TypoCorrector? typoCorrector;
    private readonly TechnicalVocabulary? technicalVocabulary;
    private readonly SettingsBackupService backup;
    private readonly CorrectionFeedbackTracker feedback;
    private readonly SemaphoreSlim serial = new(1, 1);

    public SettingsOwner(SwitcherSettings settings, IWordDictionary dictionary,
        LearnedWordsStore learnedWords, PersonalFrequencyStore frequency,
        TimeProvider? clock = null, SettingsStore? settingsStore = null, TypoCorrector? typoCorrector = null,
        TechnicalVocabulary? technicalVocabulary = null)
    {
        this.settings = settings;
        this.settingsStore = settingsStore;
        this.learnedWords = learnedWords;
        this.frequency = frequency;
        this.dictionary = dictionary;
        this.typoCorrector = typoCorrector;
        this.technicalVocabulary = technicalVocabulary;
        this.clock = clock ?? TimeProvider.System;
        settings.Validate();
        RemoveRetiredPreferences();
        detector = new(dictionary);
        instant = new(dictionary);
        backup = new(settings, learnedWords);
        feedback = new(settings, learnedWords, frequency);
        publishedInput = BuildSystemInputSnapshot();
    }

    public SystemInputSnapshot PublishedInput => Volatile.Read(ref publishedInput);
    public SwitcherSettings PublishedSettings => PublishedInput.Settings;
    internal bool HasBaseDictionary { get; init; } = true;
    internal bool RecoveredLocalData { get; init; }
    internal bool HasSessionOnlyData { get; init; }
    public event EventHandler? SettingsPublished;
    public event EventHandler? StateChanged;

    public SystemInputDecision CreateSystemInputDecision(SwitcherSettings settings) =>
        ReferenceEquals(settings, PublishedInput.Settings) ? PublishedInput.Decision :
            new(detector, instant, new ExceptionsService(settings), settings, dictionary, typoCorrector,
                technicalVocabulary: technicalVocabulary);

    private SystemInputSnapshot BuildSystemInputSnapshot()
    {
        var copy = SettingsStore.DetachedCopy(settings);
        return new(copy, new(detector, instant, new ExceptionsService(copy), copy, dictionary,
            typoCorrector, learnedWords.GetEvidence(frequency), technicalVocabulary));
    }

    internal bool ApplyLearningFeedback(BackgroundLearningFeedback item)
    {
        bool changed = false;
        serial.Wait();
        try
        {
            if (!settings.IsLearningEnabled || item.Kind == BackgroundLearningKind.Reset)
            {
                feedback.Reset();
                return false;
            }

            if (item.Original is not { } original)
                return false;

            var now = clock.GetUtcNow();
            if (item.Kind == BackgroundLearningKind.CompletedWord)
            {
                if (frequency.Bump(original, item.Corrected, now) == BumpOutcome.Promoted)
                {
                    PublishSettings();
                    changed = true;
                }
                return true;
            }

            if (item.Corrected is not { } corrected)
                return false;

            switch (item.Kind)
            {
                case BackgroundLearningKind.AutomaticCorrection:
                    feedback.RecordAutoCorrection(original, corrected, item.WasLearned, now);
                    return true;
                case BackgroundLearningKind.ManualCorrection:
                    feedback.ConfirmManualFix(original, corrected, now);
                    PublishSettings();
                    changed = true;
                    return true;
                case BackgroundLearningKind.RevertedCorrection:
                    if (!feedback.ConfirmUndo(original, corrected, now))
                        return false;
                    PublishSettings();
                    changed = true;
                    return true;
                default:
                    return false;
            }
        }
        finally
        {
            serial.Release();
            if (changed)
                StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool IsAutoSwitchEnabled => PublishedSettings.IsAutoSwitchEnabled;

    public ValueTask RefreshAsync() => ValueTask.CompletedTask;

    public ValueTask<SettingsSnapshot> GetSettingsSnapshotAsync() =>
        WithOwnerAsync(() => new SettingsSnapshot(settings, learnedWords, frequency,
            typoCorrector?.IsAvailable(Language.English) == true,
            typoCorrector?.IsAvailable(Language.Russian) == true, technicalVocabulary is not null));


    public async ValueTask DeleteWordAsync(string word, Language language)
    {
        if (!Enum.IsDefined(language) || !SwitcherSettings.IsValidIdentifier(word))
            throw new ArgumentException("Invalid vocabulary deletion.");

        await WithOwnerAsync(() =>
        {
            learnedWords.Unlearn(word, language);
            frequency.Unlearn(word, language);
            PublishSettings();
            return true;
        }).ConfigureAwait(false);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask ClearWordsAsync()
    {
        await WithOwnerAsync(() =>
        {
            learnedWords.RemoveAll();
            frequency.RemoveAll();
            PublishSettings();
            return true;
        }).ConfigureAwait(false);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask UpdateSettingsAsync(Action<SwitcherSettings> update)
    {
        ArgumentNullException.ThrowIfNull(update);
        try
        {
            await WithOwnerAsync(() =>
            {
                update(settings);
                settings.Validate();
                RemoveRetiredPreferences();
                if (!settings.IsLearningEnabled)
                    feedback.Reset();
                PublishSettings();
                return true;
            }).ConfigureAwait(false);
        }
        finally { StateChanged?.Invoke(this, EventArgs.Empty); }
    }

    public async ValueTask<BackupImportResult> ImportBackupAsync(ReadOnlyMemory<byte> json)
    {
        var result = await WithOwnerAsync(() =>
        {
            var imported = backup.Import(json.Span);
            RemoveRetiredPreferences();
            feedback.Reset();
            PublishSettings();
            return imported;
        }).ConfigureAwait(false);
        StateChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public ValueTask<string> ExportBackupAsync() => WithOwnerAsync(() => backup.Export(clock.GetUtcNow()));

    public async ValueTask SaveAsync()
    {
        if (!await SaveAvailableAsync().ConfigureAwait(false))
            throw new IOException("Some local data is only available for this session.");
    }

    internal ValueTask<bool> SaveAvailableAsync() =>
        WithOwnerAsync(() =>
        {
            if (settingsStore is null && !HasSessionOnlyData)
                throw new InvalidOperationException("No local settings store was supplied.");
            settingsStore?.Save(settings);
            learnedWords.Save();
            frequency.Save();
            return !HasSessionOnlyData;
        });

    private void PublishSettings()
    {
        Volatile.Write(ref publishedInput, BuildSystemInputSnapshot());
        SettingsPublished?.Invoke(this, EventArgs.Empty);
    }

    // Старые JSON-файлы и резервные копии принимаются по прежней схеме.
    // Настройки удалённого режима не применяются и не переносятся в рабочее состояние.
    private void RemoveRetiredPreferences()
    {
        settings.IsRuntimeEnabled = false;
        settings.UseSpellingEvidence = false;
        settings.IsManualLayoutInProtectedFieldsEnabled = false;
        settings.IsGameModeEnabled = false;
        settings.IsPerAppLayoutEnabled = false;
        settings.IsLayoutSoundEnabled = false;
        settings.AppProfiles.Clear();
        settings.ManualLayoutOverrides.Clear();
        settings.RememberedLayouts.Clear();
    }

    private async ValueTask<T> WithOwnerAsync<T>(Func<T> action)
    {
        await serial.WaitAsync().ConfigureAwait(false);
        try { return action(); }
        finally { serial.Release(); }
    }

}
