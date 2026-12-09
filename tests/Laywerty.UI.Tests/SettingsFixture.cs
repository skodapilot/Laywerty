using System.Collections.Immutable;
using System.Globalization;
using Laywerty.Resources;
using Laywerty.Services;
using Laywerty.ViewModels;
using Laywerty.Core;
using Laywerty.Core.Detection;
using Laywerty.Core.Dictionaries;
using Laywerty.Core.Personalization;
using Laywerty.Core.Platform;
using Laywerty.Core.Settings;

namespace Laywerty.UI.Tests;

internal sealed class SettingsFixture : ISettingsOwner, IApplicationServices, ISettingsFiles, IUiDispatcher, IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    private readonly LearnedWordsStore manual;
    private readonly PersonalFrequencyStore personal;
    private readonly SettingsBackupService backup;
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly TestClock clock = new();

    public SettingsFixture(SwitcherSettings? settings = null, string culture = "en")
    {
        LiveSettings = settings ?? new();
        Store = new(Path.Combine(directory, "settings.json"));
        Dictionary = WordDictionary.Load(new StringReader("clear\nhello\nnovel\n" +
            string.Join('\n', "abcdefghi".Select(c => $"clear{c}\nhello{c}\nnovel{c}"))), new StringReader("привет"));
        manual = new(LiveSettings, Dictionary, Path.Combine(directory, "manual.json"));
        personal = new(LiveSettings, Dictionary, manual, Path.Combine(directory, "personal.json"));
        backup = new(LiveSettings, manual);
        Model = new(this, this, this, this, new UiStrings(CultureInfo.GetCultureInfo(culture)));
    }

    public SettingsViewModel Model { get; }
    public SettingsStore Store { get; }
    public SwitcherSettings LiveSettings { get; }
    public IWordDictionary Dictionary { get; }
    public int SaveCount { get; private set; }
    public int MutationCount { get; private set; }
    public int MutationAttemptCount { get; private set; }
    public int UpdateCalls { get; private set; }
    public int RefreshCalls { get; private set; }
    public int SnapshotReads { get; private set; }
    public bool RejectSave { get; set; }
    public bool RejectMutation { get; set; }
    public bool RejectUpdate { get; set; }
    public bool ThrowUpdate { get; set; }
    public bool ThrowLayoutObservation { get; set; }
    public bool CancelWrites { get; set; }
    public TaskCompletionSource<bool>? PendingBackupWrite { get; set; }
    public TaskCompletionSource<ReadOnlyMemory<byte>?>? PendingBackupRead { get; set; }
    public TaskCompletionSource<bool>? PendingSnapshotRead { get; set; }
    public TaskCompletionSource<bool>? PendingSave { get; set; }
    public string? ExportedBackup { get; private set; }
    public ReadOnlyMemory<byte>? ImportBytes { get; set; }
    public bool IsAutoSwitchEnabled => LiveSettings.IsAutoSwitchEnabled;
    public event EventHandler? StateChanged;

    public bool IsBackgroundInputActive { get; set; }
    public bool IsElevatedHost { get; set; }
    public bool CanCheckForUpdates { get; set; }
    public bool CanInstallUpdate { get; set; }
    public UpdateStatus UpdateStatus { get; set; }
    public string? OfferedUpdateVersion { get; set; }
    public string? UpdateOfferId { get; set; }
    public string? RunningUpdateVersion { get; set; }
    public string? CommittedUpdateVersion { get; set; }
    public string? CommittedExecutablePath { get; set; }
    public bool IsAutoStartAvailable { get; set; }
    public bool IsEnglishTypoCorrectionAvailable { get; set; }
    public bool IsRussianTypoCorrectionAvailable { get; set; }
    public bool IsTechnicalVocabularyAvailable { get; set; }
    public AutoStartRegistrationState AutoStartState { get; private set; } = AutoStartRegistrationState.Absent;
    public AutoStartRegistrationState GetAutoStartState() => IsAutoStartAvailable
        ? AutoStartState : AutoStartRegistrationState.Unavailable;
    public ValueTask<bool> SetAutoStartAsync(bool enabled)
    {
        if (!IsAutoStartAvailable)
            return ValueTask.FromResult(false);
        AutoStartState = enabled ? AutoStartRegistrationState.Registered : AutoStartRegistrationState.Absent;
        return ValueTask.FromResult(true);
    }
    public bool CanPreviewSound { get; set; }
    public ImmutableArray<SoundChoice> SoundChoices { get; set; } = [];
    public string? PreviewedSound { get; private set; }
    public int SoundPreviewCount { get; private set; }
    public TaskCompletionSource<bool>? PendingSoundPreview { get; set; }
    public Version AppVersion { get; } = new(1, 0);

    public ImmutableArray<AvailableLayout> Layouts { get; set; } =
    [
        new("us", "US", Language.English, LayoutAvailability.Supported),
        new("uk", "UK", Language.English, LayoutAvailability.Supported),
        new("ru", "Russian", Language.Russian, LayoutAvailability.Supported),
        new("ambiguous", "Ambiguous", Language.English, LayoutAvailability.Ambiguous)
    ];

    public ImmutableArray<AvailableLayout> GetAvailableLayouts() => Layouts;
    public AvailableLayout? CurrentLayout { get; set; }
    public AvailableLayout? GetCurrentLayout() => ThrowLayoutObservation
        ? throw new IOException("private layout failure") : CurrentLayout;
    public void AdvanceClock(TimeSpan duration) => clock.Now += duration;

    public void SeedLearning()
    {
        foreach (string word in new[] { "hello", "novel" })
        {
            var corrected = new LayoutCandidate(word, Language.English);
            var original = new LayoutCandidate("привет", Language.Russian);
            Assert.Equal(RecordOutcome.Recorded, manual.RecordManualFix(corrected, original, DateTimeOffset.UnixEpoch));
        }
        foreach (string word in new[] { "hello", "clear" })
        {
            var corrected = new LayoutCandidate(word, Language.English);
            Assert.Equal(BumpOutcome.Bumped, personal.Bump(corrected, null, DateTimeOffset.UnixEpoch));
            Assert.Equal(BumpOutcome.Bumped, personal.Bump(corrected, null, DateTimeOffset.UnixEpoch.AddSeconds(1)));
        }
        LiveSettings.AutoLearned["ghbdtn"] = "привет";
    }

    public void SeedLongLearning()
    {
        foreach (string word in "abcdefghi".SelectMany(suffix => new[] { $"clear{suffix}", $"hello{suffix}", $"novel{suffix}" }))
        {
            var corrected = new LayoutCandidate(word, Language.English);
            var original = new LayoutCandidate("привет", Language.Russian);
            Assert.Equal(RecordOutcome.Recorded, manual.RecordManualFix(corrected, original, DateTimeOffset.UnixEpoch));
        }
    }

    public void SeedFilteredLearning()
    {
        var corrected = new LayoutCandidate("привет", Language.Russian);
        var original = new LayoutCandidate("hello", Language.English);
        Assert.Equal(RecordOutcome.Recorded, manual.RecordManualFix(corrected, original, DateTimeOffset.UnixEpoch));
        corrected = new LayoutCandidate("pneumonoultramicroscopicsilicovolcanoconiosis", Language.English);
        original = new LayoutCandidate("привет", Language.Russian);
        Assert.Equal(RecordOutcome.Recorded, manual.RecordManualFix(corrected, original, DateTimeOffset.UnixEpoch));
    }

    public void ReplaceManualWord(string previous, string next)
    {
        manual.Unlearn(previous, Language.English);
        var corrected = new LayoutCandidate(next, Language.English);
        var original = new LayoutCandidate("привет", Language.Russian);
        Assert.Equal(RecordOutcome.Recorded, manual.RecordManualFix(corrected, original, DateTimeOffset.UnixEpoch));
    }

    public LearnedWordsStore LoadManual() => new(Store.Load(), Dictionary, Path.Combine(directory, "manual.json"));
    public PersonalFrequencyStore LoadPersonal() => new(Store.Load(), Dictionary, LoadManual(), Path.Combine(directory, "personal.json"));

    public ValueTask RefreshAsync() => ChangeAsync(() => RefreshCalls++);

    public ValueTask UpdateSettingsAsync(Action<SwitcherSettings> update) => ChangeAsync(() =>
    {
        MutationAttemptCount++;
        if (RejectMutation)
            throw new IOException("private mutation failure");
        MutationCount++;
        update(LiveSettings);
        LiveSettings.Validate();
    });

    public async ValueTask<SettingsSnapshot> GetSettingsSnapshotAsync()
    {
        if (PendingSnapshotRead is { } pending)
            await pending.Task;
        return await ReadAsync(() =>
        {
            SnapshotReads++;
            return new SettingsSnapshot(LiveSettings, manual, personal,
                isEnglishTypoCorrectionAvailable: IsEnglishTypoCorrectionAvailable,
                isRussianTypoCorrectionAvailable: IsRussianTypoCorrectionAvailable,
                isTechnicalVocabularyAvailable: IsTechnicalVocabularyAvailable);
        });
    }

    public ValueTask DeleteWordAsync(string word, Language language) => ChangeAsync(() =>
    {
        manual.Unlearn(word, language);
        personal.Unlearn(word, language);
    });

    public ValueTask ClearWordsAsync() => ChangeAsync(() =>
    {
        manual.RemoveAll();
        personal.RemoveAll();
    });

    public async ValueTask<BackupImportResult> ImportBackupAsync(ReadOnlyMemory<byte> json)
    {
        BackupImportResult result = await ReadAsync(() => backup.Import(json.Span));
        StateChanged?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public ValueTask<string> ExportBackupAsync() => ReadAsync(() => backup.Export(DateTimeOffset.UnixEpoch));

    public async ValueTask SaveAsync()
    {
        await serial.WaitAsync();
        try
        {
            if (PendingSave is { } pending)
                await pending.Task;
            if (RejectSave)
                throw new IOException("private path");
            Store.Save(LiveSettings);
            manual.Save();
            personal.Save();
            SaveCount++;
        }
        finally
        {
            serial.Release();
        }
    }

    public ValueTask<bool> CheckForUpdatesAsync()
    {
        UpdateCalls++;
        if (ThrowUpdate)
            throw new IOException("private failure");
        return ValueTask.FromResult(!RejectUpdate);
    }

    public ValueTask<bool> InstallUpdateAsync()
    {
        UpdateCalls++;
        if (RejectUpdate || !CanInstallUpdate)
            return ValueTask.FromResult(false);
        OfferedUpdateVersion = null;
        UpdateOfferId = null;
        CanCheckForUpdates = false;
        CanInstallUpdate = false;
        UpdateStatus = UpdateStatus.ReadyToInstall;
        return ValueTask.FromResult(true);
    }

    public ValueTask<bool> PreviewSoundAsync(string soundName)
    {
        SoundPreviewCount++;
        PreviewedSound = soundName;
        return PendingSoundPreview is { } pending ? new ValueTask<bool>(pending.Task) : ValueTask.FromResult(true);
    }
    public async ValueTask<ReadOnlyMemory<byte>?> ReadBackupAsync() => PendingBackupRead is { } pending
        ? await pending.Task : ImportBytes;
    public async ValueTask<bool> WriteBackupAsync(string json)
    {
        ExportedBackup = json;
        if (PendingBackupWrite is not null)
            return await PendingBackupWrite.Task;
        return !CancelWrites;
    }

    public void Post(Action action) => action();

    private async ValueTask<T> ReadAsync<T>(Func<T> action)
    {
        await serial.WaitAsync();
        try { return action(); }
        finally { serial.Release(); }
    }

    private async ValueTask ChangeAsync(Action action)
    {
        await ReadAsync(() => { action(); return true; });
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        Model.Dispose();
        serial.Dispose();
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
