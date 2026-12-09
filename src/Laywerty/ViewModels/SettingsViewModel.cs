using System.Collections.Immutable;
using System.ComponentModel;
using Laywerty.Resources;
using Laywerty.Services;
using Laywerty.Core;
using Laywerty.Core.Detection;
using Laywerty.Core.Personalization;
using Laywerty.Core.Platform;
using Laywerty.Core.Settings;

namespace Laywerty.ViewModels;

public enum SettingToggle
{
    AutoSwitch,
    InstantCorrection,
    SingleShift,
    DoubleShift,
    SplitShift,
    SmartCase,
    Yoficator,
    Sound,
    AutoStart,
    UpdatesAutoCheck,
    UpdatesAutoInstall,
    TypoCorrection,
    Learning,
    TechnicalVocabulary,
    NumericCorrection,
    ShortWordCorrection,
    StructuredCorrection
}

/// <summary>
/// Платформонезависимые команды настроек для потока интерфейса и независимое состояние представления. Хост
/// управляет рабочим режимом и жизненным циклом; при освобождении модели представления подписки на
/// уведомления снимаются.
/// </summary>
public sealed class SettingsViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly ISettingsOwner owner;
    private readonly IApplicationServices platform;
    private readonly ISettingsFiles files;
    private readonly IUiDispatcher dispatcher;
    private readonly SemaphoreSlim presentationGate = new(1, 1);
    private int activeCommands;
    private long appliedRevision;
    private long savedRevision;
    private long saveAttempt;
    private string? saveErrorKey;
    private bool ownerRefreshPending;
    private bool hostRefreshPending;
    private bool disposed;
    private string messageKey = "Ready";

    public SettingsViewModel(ISettingsOwner owner, IApplicationServices platform,
        ISettingsFiles files, IUiDispatcher dispatcher, UiStrings strings)
    {
        this.owner = owner;
        this.platform = platform;
        this.files = files;
        this.dispatcher = dispatcher;
        Strings = strings;
        owner.StateChanged += OwnerStateChanged;
    }

    public UiStrings Strings { get; }
    public SettingsSnapshot? Settings { get; private set; }
    public ImmutableArray<AvailableLayout> AvailableLayouts { get; private set; } = [];
    public AvailableLayout? CurrentLayout { get; private set; }
    public ImmutableArray<IncompatibleBackupIdentifier> ImportWarnings { get; private set; } = [];
    public bool IsAutoSwitchEnabled => owner.IsAutoSwitchEnabled;
    public bool IsBusy => activeCommands != 0;
    public bool HasUnsavedChanges => saveErrorKey is not null || appliedRevision != savedRevision;
    internal string? SaveError => saveErrorKey is { } key ? Strings.Get(key) : null;
    public bool IsBackgroundInputActive => platform.IsBackgroundInputActive;
    public bool IsElevatedHost => platform.IsElevatedHost;
    public bool CanCheckForUpdates => platform.CanCheckForUpdates;
    public bool CanInstallUpdate => platform.CanInstallUpdate;
    public bool IsUpdateInProgress => platform.UpdateStatus is UpdateStatus.Checking or UpdateStatus.Installing;
    public string? UpdateOfferId => platform.UpdateOfferId;
    public bool UpdateRestartRequired => platform.UpdateStatus == UpdateStatus.RestartRequired;
    public bool UpdateReadyToInstall => platform.UpdateStatus == UpdateStatus.ReadyToInstall;
    public bool IsAutoStartAvailable => platform.IsAutoStartAvailable;
    public AutoStartRegistrationState AutoStartState { get; private set; }
    public bool CanPreviewSound => platform.CanPreviewSound;
    public ImmutableArray<SoundChoice> SoundChoices => platform.SoundChoices;
    public string Message => Strings.Get(messageKey);
    internal bool HasCommandMessage => messageKey != "Ready";
    internal bool MessageIsFailure { get; private set; }
    public string RuntimeStatus => Strings.Get(UpdateRestartRequired ? "UpdateRuntimeRestartRequired" : !IsBackgroundInputActive ? "RuntimeInactive" :
        IsAutoSwitchEnabled ? "RuntimeActive" : "RuntimeManualOnly");
    public string BackgroundInputStatus => Strings.Get(IsBackgroundInputActive ?
        "BackgroundInputAvailable" : "BackgroundInputUnavailable");
    internal string? RunningUpdateVersion => platform.RunningUpdateVersion;
    internal string UpdateStatusDetail => DescribeUpdates(includeRunningVersion: false);
    public string UpdatesStatus => DescribeUpdates(includeRunningVersion: true);

    private string DescribeUpdates(bool includeRunningVersion)
    {
        string status = Strings.Get(platform.UpdateStatus switch
        {
            UpdateStatus.Ready => "UpdatesAvailable",
            UpdateStatus.Available => "UpdateOfferAvailable",
            UpdateStatus.Checking => "UpdateChecking",
            UpdateStatus.NoNewerRelease => "UpdateNoNewerRelease",
            UpdateStatus.Rejected => "UpdateRejected",
            UpdateStatus.Failed => "UpdateFailed",
            UpdateStatus.Installing => "UpdateInstalling",
            UpdateStatus.Cancelled => "Cancelled",
            UpdateStatus.RestartRequired => "UpdateRestartRequired",
            UpdateStatus.ReadyToInstall => "UpdatePrepared",
            _ => "UpdatesUnavailable"
        });
        if (platform.UpdateStatus == UpdateStatus.Available && platform.OfferedUpdateVersion is { } offered)
            status = $"{Strings.Get("UpdateOfferedVersion")}: {offered}";
        if (includeRunningVersion && RunningUpdateVersion is { } running)
            status += $"\n{Strings.Get("UpdateRunningVersion")}: {running}";
        if (UpdateRestartRequired && platform.CommittedUpdateVersion is { } committed)
            status += $"\n{Strings.Get("UpdateCommittedVersion")}: {committed}";
        return status;
    }
    public string SoundStatus => Strings.Get(CanPreviewSound ? "SoundAvailable" : "SoundUnavailable");
    public string BackupExportWarning => Strings.Get("BackupExportWarning");
    public string BackupImportWarning => Strings.Get("BackupImportWarning");
    public string? SelectedEnglishLayoutId => SelectedLayout(Language.English);
    public string? SelectedRussianLayoutId => SelectedLayout(Language.Russian);
    public bool HasLayoutChoices => SelectableLayouts(Language.English).Skip(1).Any() ||
        SelectableLayouts(Language.Russian).Skip(1).Any();
    public bool HasUsableLayoutPair => SelectedEnglishLayoutId is not null && SelectedRussianLayoutId is not null;
    public string LayoutSelectionStatus => Strings.Get(HasUsableLayoutPair ? "LayoutPairReady" : "LayoutPairUnavailable");
    public string CurrentLayoutStatus => CurrentLayout is { } layout
        ? layout.IsSelectable ? layout.DisplayName : LayoutAvailabilityLabel(layout.Availability)
        : Strings.Get("UnknownLayout");
    public bool HasImportWarnings => !ImportWarnings.IsEmpty;
    public string BackupIdentifierLabel(BackupIdentifierKind kind) => Strings.Get($"BackupIdentifier{kind}");
    public string LayoutAvailabilityLabel(LayoutAvailability availability) => Strings.Get($"Layout{availability}");

    /// <summary>Первоначальная загрузка и явное обновление хоста.</summary>
    public ValueTask<bool> RefreshAsync() => RefreshAsync(preserveMessage: false);

    public ValueTask<bool> RefreshAsync(bool preserveMessage)
    {
        if (disposed)
            return ValueTask.FromResult(false);
        if (IsBusy)
        {
            hostRefreshPending = true;
            return ValueTask.FromResult(true);
        }
        return RunAsync(RefreshOwnerAsync, refresh: true, success: preserveMessage ? null : "Ready");
    }

    internal ValueTask<bool> StopAsync() =>
        RunAsync(() => PersistAsync(allowSessionOnly: true), refresh: true, success: null, allowWhileBusy: true);

    internal void NotifyStartupWarnings(SettingsOwner localOwner)
    {
        if (localOwner.RecoveredLocalData)
            SetMessage("LocalDataRecovered", isFailure: false);
        if (localOwner.HasSessionOnlyData)
            SetMessage("LocalDataSessionOnly", isFailure: true);
        if (!localOwner.HasBaseDictionary)
            SetMessage("BaseDictionaryUnavailable", isFailure: true);
    }

    public ValueTask<bool> SetToggleAsync(SettingToggle toggle, bool enabled)
    {
        if (toggle == SettingToggle.AutoStart)
            return !IsAutoStartAvailable ? Reject("AutoStartUnavailable") : RunAsync(async () =>
            {
                if (!await platform.SetAutoStartAsync(enabled))
                    return "OperationRejected";
                await owner.UpdateSettingsAsync(settings => settings.IsAutoStartEnabled = enabled);
                MarkApplied();
                return await PersistAsync();
            }, refresh: true);

        if (toggle == SettingToggle.AutoSwitch)
            return RunAsync(async () =>
            {
                bool previous = owner.IsAutoSwitchEnabled;
                await owner.UpdateSettingsAsync(settings => settings.IsAutoSwitchEnabled = enabled);
                MarkApplied();
                string? failure = await PersistAsync();
                if (failure is null && previous != enabled && owner.IsAutoSwitchEnabled == enabled)
                {
                    try { platform.PlayAutoSwitchCue(await owner.GetSettingsSnapshotAsync()); }
                    catch (Exception) { /* Ошибка воспроизведения звука не меняет результат сохранения. */ }
                }
                return failure;
            }, refresh: true);

        Action<SwitcherSettings>? update = toggle switch
        {
            SettingToggle.InstantCorrection => settings => settings.IsInstantCorrectionEnabled = enabled,
            SettingToggle.NumericCorrection => settings => settings.IsNumericCorrectionEnabled = enabled,
            SettingToggle.ShortWordCorrection => settings => settings.IsShortWordCorrectionEnabled = enabled,
            SettingToggle.StructuredCorrection => settings => settings.IsStructuredCorrectionEnabled = enabled,
            SettingToggle.TypoCorrection => settings => settings.IsTypoCorrectionEnabled = enabled,
            SettingToggle.TechnicalVocabulary => settings => settings.UseTechnicalVocabulary = enabled,
            SettingToggle.Learning => settings => settings.IsLearningEnabled = enabled,
            SettingToggle.SingleShift => settings => settings.IsSingleShiftEnabled = enabled,
            SettingToggle.DoubleShift => settings => settings.IsDoubleShiftEnabled = enabled,
            SettingToggle.SplitShift => settings => settings.IsSplitShiftEnabled = enabled,
            SettingToggle.SmartCase => settings => settings.IsSmartCaseEnabled = enabled,
            SettingToggle.Yoficator => settings => settings.IsYoficatorEnabled = enabled,
            SettingToggle.Sound => settings => settings.IsSoundEnabled = enabled,
            SettingToggle.UpdatesAutoCheck => settings => settings.UpdatesAutoCheck = enabled,
            SettingToggle.UpdatesAutoInstall => settings => settings.UpdatesAutoInstall = enabled,
            _ => null
        };
        return update is null ? Reject("InvalidPreference") : EditAsync(update);
    }

    public ValueTask<bool> SetThemeAsync(ThemePreference theme) => Enum.IsDefined(theme)
        ? EditAsync(settings => settings.ThemePreference = theme)
        : Reject("InvalidPreference");

    public ValueTask<bool> SetInterfaceLanguageAsync(InterfaceLanguage language) => Enum.IsDefined(language)
        ? EditAsync(settings => settings.InterfaceLanguage = language)
        : Reject("InvalidPreference");

    public ValueTask<bool> SetSoundAsync(string soundName) => SwitcherSettings.IsValidSoundName(soundName)
        ? EditAsync(settings => settings.LayoutSoundName = soundName)
        : Reject("InvalidSound");

    internal ValueTask<bool> SetSoundAndPreviewAsync(string soundName)
    {
        if (!SwitcherSettings.IsValidSoundName(soundName))
            return Reject("InvalidSound");
        if (Settings?.LayoutSoundName == soundName)
            return ValueTask.FromResult(true);

        return RunAsync(async () =>
        {
            await owner.UpdateSettingsAsync(settings => settings.LayoutSoundName = soundName);
            MarkApplied();
            string? failure = await PersistAsync();
            if (failure is not null)
                return failure;

            string message = "Saved";
            bool previewFailed = false;
            if (CanPreviewSound)
            {
                // Ошибка прослушивания не отменяет уже сохранённый выбор.
                try
                {
                    previewFailed = !await platform.PreviewSoundAsync(soundName);
                    message = previewFailed ? "OperationRejected" :
                        soundName == "None" ? "SoundPreviewSilent" : "SoundPreviewed";
                }
                catch (Exception)
                {
                    message = "OperationFailed";
                    previewFailed = true;
                }
            }
            if (!HasUnsavedChanges)
                SetMessage(message, previewFailed);
            return null;
        }, refresh: true, success: null);
    }

    public ValueTask<bool> PreviewSoundAsync(string soundName)
    {
        if (!SwitcherSettings.IsValidSoundName(soundName))
            return Reject("InvalidSound");
        if (!CanPreviewSound)
            return Reject("SoundUnavailable");
        return RunAsync(async () => await platform.PreviewSoundAsync(soundName) ? null : "OperationRejected",
            success: soundName == "None" ? "SoundPreviewSilent" : "SoundPreviewed");
    }

    /// <summary>Один явный предпочитаемый выбор на язык; null очищает этот выбор.</summary>
    public ValueTask<bool> SetActiveLayoutsAsync(string? englishId, string? russianId) => RunAsync(async () =>
    {
        var layouts = platform.GetAvailableLayouts();
        if ((englishId is not null && !IsSelectable(layouts, englishId, Language.English)) ||
            (russianId is not null && !IsSelectable(layouts, russianId, Language.Russian)) ||
            (englishId is not null && englishId == russianId))
            return "InvalidLayout";

        string[] selected = new[] { englishId, russianId }.OfType<string>().ToArray();
        await owner.UpdateSettingsAsync(settings => settings.ActiveLayoutIds = selected);
        MarkApplied();
        return await PersistAsync();
    }, refresh: true);

    public ValueTask<bool> AddWordExceptionAsync(string word) =>
        word is not null && ExceptionsService.IsValidException(word) &&
        ExceptionsService.IsValidException(word.Trim().ToLowerInvariant())
        ? EditAsync(settings => new ExceptionsService(settings).AddWordException(word))
        : Reject("InvalidWordException");

    public ValueTask<bool> RemoveWordExceptionAsync(string word) => ExceptionsService.IsValidException(word)
        ? EditAsync(settings => new ExceptionsService(settings).RemoveWordException(word))
        : Reject("InvalidWordException");

    public ValueTask<bool> SetGameDeniedAsync(string appId, bool denied) => SwitcherSettings.IsValidIdentifier(appId)
        ? EditAsync(settings => settings.GameModeDeniedApps = denied
            ? settings.GameModeDeniedApps.Add(appId) : settings.GameModeDeniedApps.Remove(appId))
        : Reject("InvalidApplication");

    public ValueTask<bool> RemoveLearnedExceptionAsync(string word) => !string.IsNullOrWhiteSpace(word)
        ? EditAsync(settings => new ExceptionsService(settings).RemoveAutoLearned(word))
        : Reject("InvalidVocabulary");

    public ValueTask<bool> ClearLearnedExceptionsAsync() => EditAsync(settings => settings.AutoLearned.Clear());

    public ValueTask<bool> DeleteWordAsync(string word, Language language) =>
        Enum.IsDefined(language) && SwitcherSettings.IsValidIdentifier(word)
            ? MutateAsync(() => owner.DeleteWordAsync(word, language))
            : Reject("InvalidVocabulary");

    public ValueTask<bool> ClearWordsAsync() => MutateAsync(owner.ClearWordsAsync);

    public ValueTask<bool> ResetStatisticsAsync() => EditAsync(settings => settings.Statistics.ResetAll());

    public ValueTask<bool> SaveAsync() => RunAsync(() => PersistAsync(), refresh: true);

    public ValueTask<bool> ExportBackupAsync(bool confirmed) => !confirmed ? Reject("Cancelled") : RunAsync(async () =>
    {
        string json = await owner.ExportBackupAsync();
        return await files.WriteBackupAsync(json) ? null : "Cancelled";
    }, success: "BackupExported");

    /// <summary>Вызов после отображения предупреждения о замене/конфиденциальности и получения
    /// подтверждения.</summary>
    public ValueTask<bool> ImportBackupAsync(bool confirmed) => !confirmed ? Reject("Cancelled") : RunAsync(async () =>
    {
        ImportWarnings = [];
        Notify(nameof(ImportWarnings));
        Notify(nameof(HasImportWarnings));
        if (await files.ReadBackupAsync() is not { } json)
            return "Cancelled";

        BackupImportResult result;
        try
        {
            result = await owner.ImportBackupAsync(json);
        }
        catch (InvalidDataException)
        {
            return "InvalidBackup";
        }
        catch (NotSupportedException)
        {
            return "UnsupportedBackup";
        }
        ImportWarnings = result.IncompatibleIdentifiers;
        Notify(nameof(ImportWarnings));
        Notify(nameof(HasImportWarnings));
        MarkApplied();
        return await PersistAsync();
    }, refresh: true, success: "BackupImported");

    public ValueTask<bool> CheckForUpdatesAsync() => CanCheckForUpdates
        ? RunAsync(async () => await platform.CheckForUpdatesAsync() ? null :
            HasUnsavedChanges ? "SaveFailed" : "OperationRejected", refresh: true, success: null)
        : Reject("UpdatesUnavailable");

    public ValueTask<bool> InstallUpdateAsync() => InstallUpdateAsync(UpdateOfferId);

    public ValueTask<bool> InstallUpdateAsync(string? expectedOfferId) => CanInstallUpdate && expectedOfferId == UpdateOfferId
        ? RunAsync(async () => await platform.InstallUpdateAsync() ? null :
            HasUnsavedChanges ? "SaveFailed" : "OperationRejected", refresh: true, success: null)
        : Reject("UpdatesUnavailable");

    /// <summary>Запросы таймера хоста используют те же условия приёма команд и состояние повторных попыток
    /// владельца, что и ручные запросы.</summary>
    public ValueTask<bool> RunAutomaticUpdatesAsync() => RunAsync(async () =>
    {
        await platform.RunAutomaticUpdatesAsync();
        return HasUnsavedChanges ? "SaveFailed" : null;
    }, refresh: true, success: null);

    /// <summary>Сохраняет изменения владельца, выполненные текущей отслеживаемой командой хоста, без
    /// повторного входа в неё.</summary>
    public async ValueTask<bool> PersistHostChangesAsync()
    {
        MarkApplied();
        return await PersistAsync() is null;
    }

    public void NotifyUpdateStatus()
    {
        Notify(nameof(CanCheckForUpdates));
        Notify(nameof(CanInstallUpdate));
        Notify(nameof(IsUpdateInProgress));
        Notify(nameof(UpdatesStatus));
        Notify(nameof(UpdateRestartRequired));
        Notify(nameof(UpdateReadyToInstall));
        Notify(nameof(RuntimeStatus));
    }

    internal void NotifyHostCapabilities()
    {
        Notify(nameof(IsBackgroundInputActive));
        Notify(nameof(BackgroundInputStatus));
        Notify(nameof(IsElevatedHost));
        Notify(nameof(RuntimeStatus));
    }

    private static bool IsSelectable(ImmutableArray<AvailableLayout> layouts, string id, Language? language = null) =>
        SwitcherSettings.IsValidIdentifier(id) &&
        layouts.Count(layout => layout.Id == id) == 1 &&
        layouts.Any(layout => layout.Id == id && layout.IsSelectable && (language is null || layout.Language == language));

    internal IEnumerable<AvailableLayout> SelectableLayouts(Language language) =>
        AvailableLayouts.Where(layout => layout.Language == language && layout.IsSelectable &&
            IsSelectable(AvailableLayouts, layout.Id!, language));

    private string? SelectedLayout(Language language) => Settings is { } settings
        ? LayoutPreference.Resolve(SelectableLayouts(language).Select(layout => layout.Id!), settings.ActiveLayoutIds)
        : null;

    private ValueTask<bool> EditAsync(Action<SwitcherSettings> update) =>
        MutateAsync(() => owner.UpdateSettingsAsync(update));

    private ValueTask<bool> MutateAsync(Func<ValueTask> mutation, string success = "Saved") => RunAsync(async () =>
    {
        await mutation();
        MarkApplied();
        return await PersistAsync();
    }, refresh: true, success: success);

    private void MarkApplied()
    {
        appliedRevision++;
        Notify(nameof(HasUnsavedChanges));
    }

    private async ValueTask<string?> PersistAsync(bool allowSessionOnly = false)
    {
        long attempt = ++saveAttempt;
        long revision = appliedRevision;
        try
        {
            if (owner is SettingsOwner { HasSessionOnlyData: true } localOwner)
            {
                await localOwner.SaveAvailableAsync();
                if (!allowSessionOnly)
                {
                    saveErrorKey = "LocalDataSessionOnly";
                    Notify(nameof(HasUnsavedChanges));
                    return "LocalDataSessionOnly";
                }
            }
            else
                await owner.SaveAsync();
            savedRevision = Math.Max(savedRevision, revision);
            if (attempt == saveAttempt)
                saveErrorKey = null;
            Notify(nameof(HasUnsavedChanges));
            return null;
        }
        catch (Exception)
        {
            // Отдельные хранилища не являются транзакцией. Мутация в памяти остаётся применённой;
            // предлагается попытка повтора вместо её воспроизведения.
            if (attempt == saveAttempt)
                saveErrorKey = "SaveFailed";
            Notify(nameof(HasUnsavedChanges));
            return "SaveFailed";
        }
    }

    private async ValueTask<string?> RefreshOwnerAsync()
    {
        await owner.RefreshAsync();
        return null;
    }

    private async ValueTask<bool> RunAsync(Func<ValueTask<string?>> operation, bool refresh = false,
        string? success = "Saved", bool allowWhileBusy = false)
    {
        if (disposed)
            return false;
        if (IsBusy && !allowWhileBusy)
            return await Reject("Busy");
        activeCommands++;
        Notify(nameof(IsBusy));
        string? failure;
        try
        {
            try { failure = await operation(); }
            catch (Exception) { failure = "OperationFailed"; }

            if (refresh || ownerRefreshPending)
            {
                ownerRefreshPending = false;
                try { await RefreshPresentationAsync(); }
                catch (Exception) { failure ??= "RefreshFailed"; }
            }
            if ((failure ?? success) is { } message)
                SetMessage(message, failure is not null);
            return failure is null;
        }
        finally
        {
            await CompleteCommandAsync();
        }
    }

    private async ValueTask CompleteCommandAsync()
    {
        // Только последняя активная команда дожидается обработки запросов хоста. Остановка может немедленно
        // обратиться к владельцу и завершиться независимо от ожидающего диалога. Новый запрос во время
        // согласования или публикации требует ещё одного прохода; все вызовы до начала прохода используют
        // результат одной проверки.
        try
        {
            while (!disposed && activeCommands == 1 && hostRefreshPending)
            {
                hostRefreshPending = false;
                string? failure;
                try { failure = await RefreshOwnerAsync(); }
                catch (Exception) { failure = "OperationFailed"; }

                ownerRefreshPending = false;
                try { await RefreshPresentationAsync(); }
                catch (Exception) { failure ??= "RefreshFailed"; }

                // Отложенное успешное завершение не должно заменять статус команды;
                // показывается отложенный сбой без изменения значения возврата.
                if (failure is not null)
                    SetMessage(failure, isFailure: true);
            }
        }
        finally
        {
            // Завершите интервал занятости в том же самом цикле диспетчера, что и последняя проверка
            // ожидающего запроса, до того как ожидающий вызывающий может возобновиться.
            activeCommands--;
            Notify(nameof(IsBusy));
            if (!IsBusy && ownerRefreshPending)
            {
                ownerRefreshPending = false;
                RefreshFromOwnerNotification();
            }
        }
    }

    private ValueTask<bool> Reject(string key)
    {
        if (!disposed)
            SetMessage(key, isFailure: true);
        return ValueTask.FromResult(false);
    }

    private void SetMessage(string key, bool isFailure)
    {
        messageKey = key;
        MessageIsFailure = isFailure;
        Notify(nameof(Message));
    }

    private async ValueTask RefreshPresentationAsync()
    {
        // Команда и опубликованное уведомление владельца могут пересекаться при чтении.
        // Сериализуйте публикацию так же, как и чтение, чтобы более старый снимок не перезаписал новый.
        await presentationGate.WaitAsync();
        try
        {
            var snapshot = await owner.GetSettingsSnapshotAsync();
            if (disposed)
                return;
            Settings = snapshot;
            bool languageChanged = Strings.ApplyLanguage(snapshot.InterfaceLanguage);
            // Сохранённая предпочтительная настройка и наблюдаемая текущая раскладка
            // независимы. Неудачное наблюдение инвалидирует индикатор;
            // он должен не оставлять предыдущую раскладку выглядящей подтверждённой.
            AvailableLayouts = [];
            CurrentLayout = null;
            AutoStartState = IsAutoStartAvailable ? AutoStartRegistrationState.Unknown : AutoStartRegistrationState.Unavailable;
            try
            {
                AutoStartState = platform.GetAutoStartState();
                AvailableLayouts = platform.GetAvailableLayouts();
                CurrentLayout = platform.GetCurrentLayout();
            }
            finally
            {
                if (languageChanged)
                    Notify(nameof(Strings));
                Notify(nameof(Settings));
                Notify(nameof(AvailableLayouts));
                Notify(nameof(CurrentLayout));
                Notify(nameof(CurrentLayoutStatus));
                Notify(nameof(SelectedEnglishLayoutId));
                Notify(nameof(SelectedRussianLayoutId));
                Notify(nameof(HasLayoutChoices));
                Notify(nameof(HasUsableLayoutPair));
                Notify(nameof(LayoutSelectionStatus));
                Notify(nameof(IsBackgroundInputActive));
                Notify(nameof(BackgroundInputStatus));
                Notify(nameof(IsElevatedHost));
                NotifyUpdateStatus();
                Notify(nameof(IsAutoStartAvailable));
                Notify(nameof(AutoStartState));
                Notify(nameof(CanPreviewSound));
                Notify(nameof(SoundStatus));
                NotifyRuntime();
            }
        }
        finally { presentationGate.Release(); }
    }

    private void OwnerStateChanged(object? sender, EventArgs e) =>
        dispatcher.Post(RefreshFromOwnerNotification);

    private async void RefreshFromOwnerNotification()
    {
        if (disposed)
            return;
        NotifyRuntime();
        // Команда сама обновляет данные после сохранения. События других владельцев могут отражаться без
        // блокировки издателя событий координатора.
        if (IsBusy)
        {
            ownerRefreshPending = true;
            return;
        }
        try { await RefreshPresentationAsync(); }
        catch (Exception) { SetMessage("RefreshFailed", isFailure: true); }
    }

    private void NotifyRuntime()
    {
        Notify(nameof(IsAutoSwitchEnabled));
        Notify(nameof(RuntimeStatus));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify(string property)
    {
        if (!disposed)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
    }

    public void Dispose()
    {
        disposed = true;
        owner.StateChanged -= OwnerStateChanged;
    }
}
