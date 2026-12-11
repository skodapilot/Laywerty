using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Laywerty.Services;
using Laywerty.ViewModels;
using Laywerty.Core;
using Laywerty.Core.Detection;
using Laywerty.Core.Platform;
using Laywerty.Core.Personalization;
using Laywerty.Core.Settings;

namespace Laywerty.UI.Tests;

public class SettingsViewModelTests
{
    [Fact]
    public async Task FeatureTogglesPersistIndependentlyAndNotifyBindings()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        var changes = new List<string?>();
        model.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        Assert.True(await model.SetToggleAsync(SettingToggle.AutoSwitch, false));
        Assert.True(await model.SetToggleAsync(SettingToggle.InstantCorrection, false));
        Assert.True(await model.SetToggleAsync(SettingToggle.TypoCorrection, true));
        Assert.True(await model.SetToggleAsync(SettingToggle.TechnicalVocabulary, true));
        Assert.True(await model.SetToggleAsync(SettingToggle.NumericCorrection, false));
        Assert.True(await model.SetToggleAsync(SettingToggle.ShortWordCorrection, false));
        Assert.True(await model.SetToggleAsync(SettingToggle.StructuredCorrection, false));
        Assert.True(await model.SetToggleAsync(SettingToggle.Learning, false));
        Assert.True(await model.SetToggleAsync(SettingToggle.SingleShift, false));
        Assert.True(await model.SetToggleAsync(SettingToggle.DoubleShift, false));
        Assert.True(await model.SetToggleAsync(SettingToggle.SplitShift, false));
        Assert.True(await model.SetToggleAsync(SettingToggle.SmartCase, true));
        Assert.True(await model.SetToggleAsync(SettingToggle.Yoficator, true));
        Assert.True(await model.SetToggleAsync(SettingToggle.Sound, false));
        Assert.True(await model.SetThemeAsync(ThemePreference.Dark));
        Assert.True(await model.SetSoundAsync("Click"));

        SwitcherSettings saved = fixture.Store.Load();
        Assert.False(saved.IsAutoSwitchEnabled);
        Assert.False(saved.IsInstantCorrectionEnabled);
        Assert.True(saved.IsTypoCorrectionEnabled);
        Assert.True(model.Settings!.IsTypoCorrectionEnabled);
        Assert.True(saved.UseTechnicalVocabulary);
        Assert.True(model.Settings.UseTechnicalVocabulary);
        Assert.False(saved.IsNumericCorrectionEnabled);
        Assert.False(saved.IsShortWordCorrectionEnabled);
        Assert.False(saved.IsStructuredCorrectionEnabled);
        Assert.False(model.Settings.IsNumericCorrectionEnabled);
        Assert.False(model.Settings.IsShortWordCorrectionEnabled);
        Assert.False(model.Settings.IsStructuredCorrectionEnabled);
        Assert.False(saved.IsLearningEnabled);
        Assert.False(model.Settings.IsLearningEnabled);
        Assert.False(saved.IsSingleShiftEnabled);
        Assert.False(saved.IsDoubleShiftEnabled);
        Assert.False(saved.IsSplitShiftEnabled);
        Assert.True(saved.IsSmartCaseEnabled);
        Assert.True(saved.IsYoficatorEnabled);
        Assert.False(saved.IsSoundEnabled);
        Assert.Equal(ThemePreference.Dark, saved.ThemePreference);
        Assert.Equal("Click", saved.LayoutSoundName);
        Assert.False(model.IsAutoSwitchEnabled);
        Assert.Equal(ThemePreference.Dark, model.Settings!.ThemePreference);
        Assert.Contains(nameof(SettingsViewModel.Settings), changes);
        Assert.Contains(nameof(SettingsViewModel.IsBusy), changes);
        Assert.Contains(nameof(SettingsViewModel.IsAutoSwitchEnabled), changes);
    }

    [Fact]
    public async Task LayoutsRejectWrongLanguageAmbiguousAndMissingChoicesWithoutChangingSettings()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        Assert.Equal(4, model.AvailableLayouts.Length);
        Assert.True(await model.SetActiveLayoutsAsync("us", "ru"));
        Assert.Equal(new[] { "us", "ru" }, model.Settings!.ActiveLayoutIds.ToArray());
        int saves = fixture.SaveCount;
        Assert.False(await model.SetActiveLayoutsAsync("ru", "us"));
        Assert.False(await model.SetActiveLayoutsAsync("missing", "ru"));
        Assert.False(await model.SetActiveLayoutsAsync("ambiguous", "ru"));
        Assert.Equal(saves, fixture.SaveCount);
        Assert.Equal(new[] { "us", "ru" }, fixture.Store.Load().ActiveLayoutIds);
        Assert.Equal(model.Strings.Get("InvalidLayout"), model.Message);
        Assert.True(await model.SetActiveLayoutsAsync("uk", "ru"));
        Assert.Equal(new[] { "uk", "ru" }, fixture.Store.Load().ActiveLayoutIds);
    }

    [Fact]
    public async Task ExceptionsUseReviewedNormalization()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        Assert.True(await model.SetActiveLayoutsAsync("us", "ru"));
        Assert.True(await model.AddWordExceptionAsync("  HELLO  "));
        Assert.True(await model.SetGameDeniedAsync(@"  C:\Apps\App.EXE  ", true));
        Assert.False(await model.SetGameDeniedAsync(@"C:\Apps\", true));
        var snapshot = model.Settings!;
        Assert.Contains("hello", snapshot.WordExceptions);
        Assert.Equal(new[] { "app.exe" }, snapshot.GameModeDeniedApps);

        Assert.True(await model.RemoveWordExceptionAsync("HELLO"));
        Assert.True(await model.SetGameDeniedAsync("App", false));
        Assert.Empty(model.Settings!.WordExceptions);
        Assert.Empty(model.Settings.GameModeDeniedApps);
        Assert.Contains("hello", snapshot.WordExceptions); // Отсоединённое, неизменяемое чтение.
    }

    [Fact]
    public async Task InvalidEditsDoNotReachOwnerOrDiscloseUserData()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        int mutations = fixture.MutationCount;
        Assert.False(await model.AddWordExceptionAsync("secret/value"));
        Assert.False(await model.SetGameDeniedAsync(" ", true));
        Assert.False(await model.SetThemeAsync((ThemePreference)99));
        Assert.False(await model.SetSoundAsync("secret\0name"));
        Assert.False(await model.SetToggleAsync((SettingToggle)999, true));
        Assert.Equal(mutations, fixture.MutationCount);
        Assert.DoesNotContain("secret", model.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StoredVocabularyDeletionPersists()
    {
        using var fixture = new SettingsFixture();
        fixture.SeedLearning();
        var model = fixture.Model;
        await model.RefreshAsync();
        Assert.Equal(new[]
        {
            new DictionaryWordRow("clear", Language.English, 0, 2),
            new DictionaryWordRow("hello", Language.English, 1, 2),
            new DictionaryWordRow("novel", Language.English, 1, 0)
        }, model.Settings!.Vocabulary);
        Assert.Single(model.Settings.AutoLearned);
        Assert.True(await model.DeleteWordAsync("hello", Language.English));
        Assert.Equal(new[]
        {
            new DictionaryWordRow("clear", Language.English, 0, 2),
            new DictionaryWordRow("novel", Language.English, 1, 0)
        }, model.Settings!.Vocabulary);
        Assert.Equal("novel", Assert.Single(fixture.LoadManual().GetSnapshot().Entries).Word);
        Assert.Equal("clear", Assert.Single(fixture.LoadPersonal().GetLocalWords()).Word);
        Assert.True(await model.RemoveLearnedExceptionAsync("ghbdtn"));
        Assert.Empty(model.Settings!.AutoLearned);
        Assert.True(await model.ClearWordsAsync());
        Assert.Empty(model.Settings!.Vocabulary);
        Assert.Empty(fixture.LoadManual().GetSnapshot().Entries);
        Assert.Equal(0, fixture.LoadPersonal().Count);
    }

    [Fact]
    public async Task RejectedSaveShowsAppliedStateAndAllowsRetryWithoutReplayingMutation()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        fixture.RejectSave = true;
        Assert.False(await model.SetToggleAsync(SettingToggle.SmartCase, true));
        Assert.True(model.Settings!.IsSmartCaseEnabled);
        Assert.True(model.HasUnsavedChanges);
        Assert.Equal(model.Strings.Get("SaveFailed"), model.Message);
        Assert.DoesNotContain("private", model.Message);
        fixture.RejectSave = false;
        Assert.True(await model.SaveAsync());
        Assert.True(fixture.Store.Load().IsSmartCaseEnabled);
        Assert.False(model.HasUnsavedChanges);
        Assert.Equal(1, fixture.MutationCount);
    }

    [Fact]
    public async Task BackupCommandsRequireConfirmationPreserveConsentAndDisplayWarnings()
    {
        using var fixture = new SettingsFixture(new SwitcherSettings { IsRuntimeEnabled = true });
        fixture.IsAutoStartAvailable = true;
        var model = fixture.Model;
        await model.RefreshAsync();
        Assert.True(await model.SetToggleAsync(SettingToggle.AutoStart, true));
        Assert.True(await model.SetToggleAsync(SettingToggle.UpdatesAutoInstall, true));
        Assert.False(await model.ExportBackupAsync(false));
        Assert.Null(fixture.ExportedBackup);

        Assert.True(await model.ExportBackupAsync(true));
        using var json = JsonDocument.Parse(fixture.ExportedBackup!);
        Assert.False(json.RootElement.TryGetProperty("isRuntimeEnabled", out _));
        Assert.False(json.RootElement.TryGetProperty("isAutoStartEnabled", out _));
        var source = new SwitcherSettings { IsRuntimeEnabled = true, UpdatesAutoCheck = true, IsSmartCaseEnabled = true };
        fixture.ImportBytes = Encoding.UTF8.GetBytes(new SettingsBackupService(source,
            new LearnedWordsStore(source, fixture.Dictionary)).Export(DateTimeOffset.UnixEpoch));
        Assert.False(await model.ImportBackupAsync(false));
        Assert.False(model.Settings!.IsSmartCaseEnabled);
        Assert.True(await model.ImportBackupAsync(true));
        Assert.True(model.Settings!.IsSmartCaseEnabled);
        Assert.True(model.Settings.IsAutoStartEnabled);
        Assert.True(model.Settings.UpdatesAutoInstall);
        Assert.False(model.Settings.UpdatesAutoCheck);
        Assert.True(fixture.Store.Load().IsRuntimeEnabled);

        fixture.ImportBytes = Encoding.UTF8.GetBytes("{\"private secret\":true}");
        Assert.False(await model.ImportBackupAsync(true));
        Assert.Equal(model.Strings.Get("InvalidBackup"), model.Message);
        Assert.True(model.Settings!.IsSmartCaseEnabled);
        Assert.DoesNotContain("private", model.Message);
        Assert.NotEmpty(model.BackupImportWarning);
        Assert.NotEmpty(model.BackupExportWarning);
    }

    [Fact]
    public async Task RuntimeStatusFollowsBackgroundInputAndSavedPreference()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        Assert.Equal(model.Strings.Get("RuntimeInactive"), model.RuntimeStatus);
        Assert.Equal(model.Strings.Get("BackgroundInputUnavailable"), model.BackgroundInputStatus);

        var changes = new List<string?>();
        model.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        fixture.IsBackgroundInputActive = true;
        await model.RefreshAsync();
        Assert.Equal(model.Strings.Get("RuntimeActive"), model.RuntimeStatus);
        Assert.Equal(model.Strings.Get("BackgroundInputAvailable"), model.BackgroundInputStatus);
        Assert.Contains(nameof(SettingsViewModel.IsBackgroundInputActive), changes);
        Assert.Contains(nameof(SettingsViewModel.BackgroundInputStatus), changes);
        Assert.Contains(nameof(SettingsViewModel.RuntimeStatus), changes);

        Assert.True(await model.SetToggleAsync(SettingToggle.AutoSwitch, false));
        Assert.Equal(model.Strings.Get("RuntimeManualOnly"), model.RuntimeStatus);


        fixture.IsBackgroundInputActive = false;
        await model.RefreshAsync();
        Assert.Equal(model.Strings.Get("RuntimeInactive"), model.RuntimeStatus);
    }

    [Fact]
    public async Task ElevatedHostStateComesFromThePlatform()
    {
        using var fixture = new SettingsFixture { IsElevatedHost = true };
        var model = fixture.Model;
        Assert.True(model.IsElevatedHost);
        var changes = new List<string?>();
        model.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        await model.RefreshAsync();
        Assert.Equal(model.Strings.Get("RuntimeInactive"), model.RuntimeStatus);
        Assert.Contains(nameof(SettingsViewModel.IsElevatedHost), changes);
    }

    [Fact]
    public async Task OptInsDoNotInvokeUnavailableIntegrations()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        Assert.False(model.IsBackgroundInputActive);
        Assert.False(model.CanCheckForUpdates);
        Assert.False(model.CanInstallUpdate);
        Assert.True(await model.SetToggleAsync(SettingToggle.UpdatesAutoInstall, true));
        Assert.False(await model.SetToggleAsync(SettingToggle.AutoStart, true));
        Assert.False(model.Settings!.UpdatesAutoCheck);
        Assert.True(model.Settings.UpdatesAutoInstall);
        Assert.False(model.Settings.IsAutoStartEnabled);
        Assert.True(await model.SetToggleAsync(SettingToggle.UpdatesAutoCheck, true));
        Assert.True(await model.SetToggleAsync(SettingToggle.UpdatesAutoInstall, false));
        Assert.True(model.Settings!.UpdatesAutoCheck);
        Assert.False(model.Settings.UpdatesAutoInstall);
        Assert.False(await model.CheckForUpdatesAsync());
        Assert.False(await model.InstallUpdateAsync());
        Assert.Equal(0, fixture.UpdateCalls);
        Assert.Equal(model.Strings.Get("UpdatesUnavailable"), model.Message);
    }

    [Fact]
    public async Task StatisticsResetClearsSavedCounters()
    {
        using var fixture = new SettingsFixture();
        fixture.LiveSettings.Statistics.AutoSwitchCount = 42;
        fixture.LiveSettings.Statistics.TypoFixCount = 9;
        fixture.LiveSettings.Statistics.ShiftSwitchCount = 11;
        fixture.LiveSettings.Statistics.OptionSwitchCount = 27;
        fixture.LiveSettings.Statistics.FirstLaunchDate = DateTimeOffset.UnixEpoch;
        await fixture.Model.RefreshAsync();
        Assert.True(await fixture.Model.ResetStatisticsAsync());
        Assert.Equal(0, fixture.Model.Settings!.Statistics.AutoSwitchCount);
        var saved = fixture.Store.Load().Statistics;
        Assert.Equal(0, saved.TypoFixCount);
        Assert.Equal(0, saved.ShiftSwitchCount);
        Assert.Equal(0, saved.OptionSwitchCount);
        Assert.Null(saved.FirstLaunchDate);
    }

    [Fact]
    public async Task OwnerNotificationDuringNonMutatingCommandIsReflectedAfterCompletion()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        fixture.PendingBackupWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> exporting = model.ExportBackupAsync(true).AsTask();
        try
        {
            Assert.True(model.IsBusy);
            await fixture.UpdateSettingsAsync(settings => settings.IsSmartCaseEnabled = true);
        }
        finally
        {
            fixture.PendingBackupWrite.SetResult(true);
        }
        Assert.True(await exporting);
        Assert.True(model.Settings!.IsSmartCaseEnabled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HostRefreshesDuringBackupTransferCoalesceAndObserveLatestLayout(bool writeSucceeded)
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        fixture.CurrentLayout = fixture.Layouts[0];
        Assert.True(await model.RefreshAsync());
        Assert.Equal("us", model.CurrentLayout?.Id);
        int refreshes = fixture.RefreshCalls;
        int snapshots = fixture.SnapshotReads;
        fixture.PendingBackupWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> exporting = model.ExportBackupAsync(true).AsTask();
        bool firstRefresh;
        bool secondRefresh;
        try
        {
            Assert.True(model.IsBusy);
            fixture.CurrentLayout = fixture.Layouts[1];
            firstRefresh = await model.RefreshAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            fixture.CurrentLayout = fixture.Layouts[2];
            secondRefresh = await model.RefreshAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(refreshes, fixture.RefreshCalls);
            Assert.Equal("us", model.CurrentLayout?.Id);
        }
        finally
        {
            fixture.PendingBackupWrite.SetResult(writeSucceeded);
        }
        Assert.Equal(writeSucceeded, await exporting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("ru", model.CurrentLayout?.Id);
        Assert.True(firstRefresh);
        Assert.True(secondRefresh);
        Assert.Equal(refreshes + 1, fixture.RefreshCalls);
        Assert.Equal(snapshots + 1, fixture.SnapshotReads);
        Assert.Equal(model.Strings.Get(writeSucceeded ? "BackupExported" : "Cancelled"), model.Message);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task HostRefreshRequestedWhilePublishingDeferredObservationIsNotLost()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        fixture.CurrentLayout = fixture.Layouts[0];
        Assert.True(await model.RefreshAsync());
        int refreshes = fixture.RefreshCalls;
        Task<bool>? nextRefresh = null;
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsViewModel.CurrentLayout) && model.CurrentLayout?.Id == "uk")
            {
                fixture.CurrentLayout = fixture.Layouts[2];
                nextRefresh = model.RefreshAsync().AsTask();
            }
        };
        fixture.PendingBackupWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> exporting = model.ExportBackupAsync(true).AsTask();
        try
        {
            fixture.CurrentLayout = fixture.Layouts[1];
            await model.RefreshAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            fixture.PendingBackupWrite.SetResult(true);
        }
        Assert.True(await exporting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("ru", model.CurrentLayout?.Id);
        Assert.NotNull(nextRefresh);
        Assert.True(await nextRefresh.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(refreshes + 2, fixture.RefreshCalls);
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task HostRefreshAtDeferredDrainCompletionCannotBeStranded()
    {
        using var fixture = new SettingsFixture();
        using var ui = new ControlledUiContext();
        var model = fixture.Model;
        fixture.CurrentLayout = fixture.Layouts[0];
        Assert.True(await model.RefreshAsync());
        int refreshes = fixture.RefreshCalls;
        fixture.PendingBackupWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.PendingSnapshotRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>? exporting = null;
        Task<bool>? nextRefresh = null;
        try
        {
            ui.Invoke(() =>
            {
                exporting = model.ExportBackupAsync(true).AsTask();
                Assert.True(model.IsBusy);
                fixture.CurrentLayout = fixture.Layouts[1];
                Assert.True(model.RefreshAsync().IsCompletedSuccessfully);
            });
            fixture.PendingBackupWrite.SetResult(true);
            ui.RunUntil(() => fixture.RefreshCalls == refreshes + 1);
            Assert.True(model.IsBusy);
            Assert.Equal("us", model.CurrentLayout?.Id);

            fixture.PendingSnapshotRead.SetResult(true);
            ui.RunUntil(() => model.CurrentLayout?.Id == "uk");
            // Публикация завершается за один шаг диспетчера. Продолжение ожидания обработки выполняется на
            // следующем шаге; внешнее завершение команды ещё не возобновилось.
            ui.RunNext();
            Assert.NotNull(exporting);
            Assert.False(exporting.IsCompleted);
            ui.Invoke(() =>
            {
                fixture.CurrentLayout = fixture.Layouts[2];
                nextRefresh = model.RefreshAsync().AsTask();
            });
            Assert.NotNull(nextRefresh);
            ui.RunUntil(() => exporting.IsCompleted && nextRefresh.IsCompleted);
            Assert.True(await exporting);
            Assert.True(await nextRefresh);
            Assert.Equal("ru", model.CurrentLayout?.Id);
            Assert.Equal(refreshes + 2, fixture.RefreshCalls);
            Assert.False(model.IsBusy);
        }
        finally
        {
            fixture.PendingBackupWrite.TrySetResult(true);
            fixture.PendingSnapshotRead.TrySetResult(true);
            ui.RunUntil(() => (exporting?.IsCompleted ?? true) && (nextRefresh?.IsCompleted ?? true));
        }
    }

    [Fact]
    public async Task DisposingWithDeferredHostRefreshDoesNotEnterOwnerAfterCommandFinishes()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        Assert.True(await model.RefreshAsync());
        int refreshes = fixture.RefreshCalls;
        fixture.PendingBackupWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> exporting = model.ExportBackupAsync(true).AsTask();
        try
        {
            Assert.True(await model.RefreshAsync());
            model.Dispose();
            Assert.False(await model.RefreshAsync());
        }
        finally
        {
            fixture.PendingBackupWrite.SetResult(true);
        }
        Assert.True(await exporting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(refreshes, fixture.RefreshCalls);
        Assert.False(model.IsBusy);
    }

    // Каждый отправленный обратный вызов использует отдельный экземпляр контекста той же очереди интерфейса.
    // Продолжения ожидания, захваченные на предыдущем шаге, ставятся в очередь вместо немедленного
    // выполнения, что позволяет наблюдать промежуток завершения.
    private sealed class ControlledUiContext : IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> queue = new();

        private sealed class Context(BlockingCollection<(SendOrPostCallback Callback, object? State)> queue)
            : SynchronizationContext
        {
            public override void Post(SendOrPostCallback callback, object? state) => queue.Add((callback, state));
        }

        public void Invoke(Action action)
        {
            SynchronizationContext? previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new Context(queue));
            try { action(); }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        }

        public void RunNext()
        {
            Assert.True(queue.TryTake(out var work, TimeSpan.FromSeconds(5)), "Expected a queued UI continuation.");
            Invoke(() => work.Callback(work.State));
        }

        public void RunUntil(Func<bool> condition)
        {
            for (int turn = 0; !condition(); turn++)
            {
                Assert.True(turn < 32, "Expected the UI operation to complete.");
                RunNext();
            }
        }

        public void Dispose() => queue.Dispose();
    }

    [Fact]
    public async Task DeferredRefreshFailureIsSanitizedWithoutMisreportingSuccessfulBackupWrite()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        fixture.CurrentLayout = fixture.Layouts[0];
        Assert.True(await model.RefreshAsync());
        fixture.PendingBackupWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> exporting = model.ExportBackupAsync(true).AsTask();
        try
        {
            fixture.ThrowLayoutObservation = true;
            await model.RefreshAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            fixture.PendingBackupWrite.SetResult(true);
        }
        Assert.True(await exporting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Null(model.CurrentLayout);
        Assert.Equal(model.Strings.Get("RefreshFailed"), model.Message);
        Assert.False(model.IsBusy);
        fixture.ThrowLayoutObservation = false;
        fixture.CurrentLayout = fixture.Layouts[2];
        Assert.True(await model.RefreshAsync());
        Assert.Equal("ru", model.CurrentLayout?.Id);
    }

    [Fact]
    public async Task StopRemainsAvailableWhileAnotherCommandAwaitsFileTransfer()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        fixture.PendingBackupWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> exporting = model.ExportBackupAsync(true).AsTask();
        int refreshes = fixture.RefreshCalls;
        try
        {
            Assert.True(model.IsBusy);
            fixture.CurrentLayout = fixture.Layouts[1];
            await model.RefreshAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(await model.StopAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.False(fixture.Store.Load().IsRuntimeEnabled);
            Assert.True(model.IsBusy);
            Assert.Equal(refreshes, fixture.RefreshCalls);
            // Другое наблюдение хоста, после остановки, но до окончания диалогового окна.
            fixture.CurrentLayout = fixture.Layouts[2];
            await model.RefreshAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            fixture.PendingBackupWrite.SetResult(true);
        }
        Assert.True(await exporting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(model.IsBusy);
        Assert.Equal("ru", model.CurrentLayout?.Id);
        Assert.Equal(refreshes + 1, fixture.RefreshCalls);
    }

    [Fact]
    public async Task ExplicitSaveFailureOffersRetryEvenWithoutPriorViewModelMutation()
    {
        using var fixture = new SettingsFixture();
        await fixture.Model.RefreshAsync();
        fixture.RejectSave = true;
        Assert.False(await fixture.Model.SaveAsync());
        Assert.True(fixture.Model.HasUnsavedChanges);
        fixture.RejectSave = false;
        Assert.True(await fixture.Model.SaveAsync());
        Assert.False(fixture.Model.HasUnsavedChanges);
    }

    [Fact]
    public async Task UniqueLayoutsAreSelectedAutomaticallyWithoutChangingSavedPreferences()
    {
        using var fixture = new SettingsFixture(new SwitcherSettings { ActiveLayoutIds = ["uk", "ru"] });
        fixture.Layouts = fixture.Layouts.RemoveAt(1);
        await fixture.Model.RefreshAsync();
        Assert.Equal("us", fixture.Model.SelectedEnglishLayoutId);
        Assert.Equal("ru", fixture.Model.SelectedRussianLayoutId);
        Assert.True(fixture.Model.HasUsableLayoutPair);
        Assert.Equal(new[] { "uk", "ru" }, fixture.LiveSettings.ActiveLayoutIds);
        Assert.Equal(0, fixture.SaveCount);
    }

    [Fact]
    public async Task MissingLayoutRemainsStoredButIsNotPresentedAsUsable()
    {
        using var fixture = new SettingsFixture();
        await fixture.Model.RefreshAsync();
        Assert.True(await fixture.Model.SetActiveLayoutsAsync("us", "ru"));
        Assert.True(fixture.Model.HasUsableLayoutPair);
        fixture.Layouts = fixture.Layouts.RemoveAt(2);
        await fixture.Model.RefreshAsync();
        Assert.False(fixture.Model.HasUsableLayoutPair);
        Assert.Equal("us", fixture.Model.SelectedEnglishLayoutId);
        Assert.Null(fixture.Model.SelectedRussianLayoutId);
        Assert.Equal(new[] { "us", "ru" }, fixture.Model.Settings!.ActiveLayoutIds.ToArray());
        Assert.Equal(fixture.Model.Strings.Get("LayoutPairUnavailable"), fixture.Model.LayoutSelectionStatus);
        Assert.True(await fixture.Model.SetActiveLayoutsAsync("us", null));
        Assert.Equal("us", Assert.Single(fixture.Store.Load().ActiveLayoutIds));
    }

    [Fact]
    public async Task CurrentLayoutIndicatorRepresentsOnlyHostConfirmedObservation()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        Assert.Null(model.CurrentLayout);
        Assert.Equal(model.Strings.Get("UnknownLayout"), model.CurrentLayoutStatus);
        await model.SetActiveLayoutsAsync("us", "ru");
        Assert.Null(model.CurrentLayout);
        fixture.CurrentLayout = fixture.Layouts[2];
        await model.RefreshAsync();
        Assert.Equal("ru", model.CurrentLayout?.Id);
        Assert.Equal("Russian", model.CurrentLayoutStatus);
        fixture.ThrowLayoutObservation = true;
        Assert.False(await model.RefreshAsync());
        Assert.Null(model.CurrentLayout);
        Assert.Equal(model.Strings.Get("RefreshFailed"), model.Message);
        Assert.Equal(new[] { "us", "ru" }, model.Settings!.ActiveLayoutIds.ToArray());
        fixture.ThrowLayoutObservation = false;
        fixture.CurrentLayout = null;
        await model.RefreshAsync();
        Assert.Null(model.CurrentLayout);
    }

    [Fact]
    public async Task ManualUpdateRequestsReportActualRejectedAndFailedResults()
    {
        using var fixture = new SettingsFixture();
        fixture.CanCheckForUpdates = true;
        fixture.CanInstallUpdate = true;
        var model = fixture.Model;
        await model.RefreshAsync();
        fixture.RejectUpdate = true;
        Assert.False(await model.InstallUpdateAsync());
        Assert.Equal(model.Strings.Get("OperationRejected"), model.Message);
        fixture.ThrowUpdate = true;
        Assert.False(await model.CheckForUpdatesAsync());
        Assert.Equal(model.Strings.Get("OperationFailed"), model.Message);
        fixture.RejectUpdate = false;
        fixture.ThrowUpdate = false;
        Assert.True(await model.CheckForUpdatesAsync());
        Assert.True(await model.InstallUpdateAsync());
        Assert.Equal(4, fixture.UpdateCalls);
        Assert.False(model.Settings!.UpdatesAutoCheck);
        Assert.False(model.Settings.UpdatesAutoInstall);
    }

    [Fact]
    public async Task UpdateStatusDistinguishesAvailableReleaseAndCommittedVersionFromRunningVersion()
    {
        using var fixture = new SettingsFixture();
        fixture.CanCheckForUpdates = true;
        fixture.CanInstallUpdate = true;
        fixture.UpdateStatus = UpdateStatus.Available;
        fixture.OfferedUpdateVersion = "1.2.3";
        fixture.UpdateOfferId = "offer-1";
        var model = fixture.Model;
        await model.RefreshAsync();
        Assert.Equal("Available version: 1.2.3", model.UpdatesStatus);
        fixture.UpdateOfferId = "offer-2";
        Assert.False(await model.InstallUpdateAsync("offer-1"));
        Assert.Equal(0, fixture.UpdateCalls);
        fixture.CanCheckForUpdates = false;
        fixture.CanInstallUpdate = false;
        fixture.UpdateStatus = UpdateStatus.RestartRequired;
        fixture.RunningUpdateVersion = "1.2.2";
        fixture.CommittedUpdateVersion = "1.2.3";
        fixture.CommittedExecutablePath = @"C:\fixture\verified.exe";
        fixture.IsBackgroundInputActive = true;
        await model.RefreshAsync();
        Assert.Equal(model.Strings.Get("UpdateRuntimeRestartRequired"), model.RuntimeStatus);
        Assert.Equal("A new version is installed. Restart the application.\nCurrent version: 1.2.2\nInstalled version: 1.2.3",
            model.UpdatesStatus);
        Assert.False(model.CanInstallUpdate);
    }

    [Fact]
    public async Task CancelledFileTransferDoesNotApplyOrSaveAnything()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        fixture.CancelWrites = true;
        Assert.False(await model.ExportBackupAsync(true));
        Assert.False(await model.ImportBackupAsync(true));
        Assert.Equal(model.Strings.Get("Cancelled"), model.Message);
        Assert.Equal(0, fixture.SaveCount);
        Assert.Equal(0, fixture.MutationCount);
    }

    [Fact]
    public async Task UpstreamImportExposesCompatibilityWarningsWithoutApplyingIdentifiers()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        await model.SetActiveLayoutsAsync("us", "ru");
        fixture.ImportBytes = Encoding.UTF8.GetBytes("""
            {
              "formatVersion": 1, "createdAt": 1000,
              "preferences": {
                "autoSwitchEnabled": false, "soundEnabled": false, "layoutSoundEnabled": false,
                "layoutSoundName": "Glass", "yoficatorEnabled": true, "splitShiftEnabled": false,
                "pasteNoFormatEnabled": false, "singleShiftEnabled": false, "doubleShiftEnabled": false,
                "instantCorrectionEnabled": false,
                "snippetExpansionEnabled": false, "smartCaseEnabled": true, "verboseLogEnabled": true,
                "activeLayoutIDs": ["com.apple.keylayout.US"], "themePreference": "dark"
              },
              "wordExceptions": ["hello"],
              "appProfiles": {
                "com.app.editor": {"blockAutoSwitch": false, "blockInstantCorrection": true, "blockHotkeys": false}
              },
              "autoLearned": {}, "snippets": {}, "perAppLayoutEnabled": true,
              "manualLayoutOverrides": {}, "rememberedLayouts": {}, "learnedWords": []
            }
            """);
        Assert.True(await model.ImportBackupAsync(true));
        Assert.Equal(2, model.ImportWarnings.Length);
        Assert.True(model.HasImportWarnings);
        Assert.Contains(model.ImportWarnings, warning => warning.Kind == BackupIdentifierKind.AppProfile &&
            warning.Identifier == "com.app.editor");
        Assert.Contains(model.ImportWarnings, warning => warning.Kind == BackupIdentifierKind.ActiveLayout &&
            warning.Identifier == "com.apple.keylayout.US");
        Assert.DoesNotContain("com.app.editor", fixture.LiveSettings.AppProfiles.Keys);
        Assert.Equal(new[] { "us", "ru" }, model.Settings!.ActiveLayoutIds.ToArray());
        Assert.Contains("hello", model.Settings.WordExceptions);
        Assert.DoesNotContain("com.app.editor", model.Message);
    }

    [Fact]
    public async Task SoundPreviewIsExplicitAndDoesNotChangePreference()
    {
        using var fixture = new SettingsFixture();
        var model = fixture.Model;
        await model.RefreshAsync();
        Assert.False(await model.PreviewSoundAsync("Click"));
        Assert.Equal(model.Strings.Get("SoundUnavailable"), model.Message);
        fixture.CanPreviewSound = true;
        Assert.True(await model.PreviewSoundAsync("Click"));
        Assert.Equal("Pop", model.Settings!.LayoutSoundName);
        Assert.Equal(0, fixture.SaveCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SoundSelectionPreservesSaveOutcomeWhenStopOverlapsPreview(bool rejectStopSave)
    {
        using var fixture = new SettingsFixture { CanPreviewSound = true };
        var model = fixture.Model;
        await model.RefreshAsync();
        var preview = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.PendingSoundPreview = preview;
        var selection = model.SetSoundAndPreviewAsync("Glass").AsTask();
        try
        {
            Assert.False(selection.IsCompleted);
            Assert.Equal("Glass", fixture.Store.Load().LayoutSoundName);
            Assert.Equal(1, fixture.SoundPreviewCount);
            fixture.RejectSave = rejectStopSave;
            Assert.Equal(!rejectStopSave, await model.StopAsync());
            Assert.True(model.IsBusy);
            preview.SetResult(rejectStopSave);
            Assert.True(await selection);
            Assert.False(model.IsBusy);
            Assert.Equal(rejectStopSave, model.HasUnsavedChanges);
            Assert.Equal(model.Strings.Get(rejectStopSave ? "SaveFailed" : "OperationRejected"), model.Message);
            Assert.True(model.MessageIsFailure);
            Assert.Equal("Glass", model.Settings!.LayoutSoundName);
            Assert.Equal("Glass", fixture.PreviewedSound);
            Assert.Equal(1, fixture.MutationAttemptCount);
            Assert.Equal(1, fixture.MutationCount);
            Assert.Equal(rejectStopSave ? 1 : 2, fixture.SaveCount);
            Assert.Equal(1, fixture.SoundPreviewCount);

            fixture.RejectSave = false;
            if (rejectStopSave)
                Assert.True(await model.SaveAsync());
            Assert.True(await model.SetSoundAndPreviewAsync("Glass"));
            Assert.False(model.HasUnsavedChanges);
            Assert.Equal(1, fixture.MutationCount);
            Assert.Equal(2, fixture.SaveCount);
            Assert.Equal(1, fixture.SoundPreviewCount);
        }
        finally
        {
            preview.TrySetResult(false);
            await selection;
        }
    }
}
