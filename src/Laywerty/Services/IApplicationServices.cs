using System.Collections.Immutable;
using Laywerty.Core;
using Laywerty.Core.Platform;
using Laywerty.Core.Settings;

namespace Laywerty.Services;

public enum LayoutAvailability
{
    Supported,
    Unsupported,
    Ambiguous
}

public enum AutoStartRegistrationState
{
    Unavailable,
    Absent,
    Registered,
    DifferentCommand,
    Unknown
}

public enum UpdateStatus
{
    Unavailable, Ready, Checking, Available, NoNewerRelease, Rejected, Failed,
    Installing, Cancelled, RestartRequired, ReadyToInstall
}

/// <summary>Дескриптор представления, предоставленный хостом, никогда не является нативным указателем
/// раскладки.</summary>
public sealed record AvailableLayout(string? Id, string DisplayName, Language? Language, LayoutAvailability Availability)
{
    public bool IsSelectable => Availability == LayoutAvailability.Supported && SwitcherSettings.IsValidIdentifier(Id) &&
        Language is Core.Language.English or Core.Language.Russian;
}

/// <summary>Название звука и ключ ресурса для его конкретного метки представления в хосте.</summary>
public sealed record SoundChoice(string Name, string LabelKey);

/// <summary>
/// Возможности хоста и дополнительные интеграции. Свойства возможностей описывают фактическую доступность.
/// Настройки обновлений и звуковых предпочтений сохраняются отдельно.
/// Подтверждение явной регистрации на запуске с помощью ярлыка происходит независимо до обновления локальных
/// настроек.
/// </summary>
public interface IApplicationServices
{
    bool IsBackgroundInputActive { get; }
    bool IsElevatedHost => false;
    bool CanCheckForUpdates { get; }
    bool CanInstallUpdate { get; }
    UpdateStatus UpdateStatus => CanCheckForUpdates || CanInstallUpdate ? UpdateStatus.Ready : UpdateStatus.Unavailable;
    string? OfferedUpdateVersion => null;
    string? UpdateOfferId => null;
    string? RunningUpdateVersion => null;
    string? CommittedUpdateVersion => null;
    string? CommittedExecutablePath => null;
    bool IsAutoStartAvailable { get; }
    bool CanPreviewSound { get; }
    ImmutableArray<SoundChoice> SoundChoices => [];
    Version AppVersion { get; }
    ImmutableArray<AvailableLayout> GetAvailableLayouts();
    /// <summary>Возвращает подтверждённую хостом текущую раскладку или null, если она неизвестна.</summary>
    AvailableLayout? GetCurrentLayout();
    /// <summary>Наблюдение только для чтения регистрации, отличное от сохраненного согласия.</summary>
    AutoStartRegistrationState GetAutoStartState();
    /// <summary>Истинно только тогда, когда подтверждено явное включение/отключение запроса.</summary>
    ValueTask<bool> SetAutoStartAsync(bool enabled);

    // True означает подтверждённый успешный запрос; false — отказ.
    // Хост должен установить доверие к обновлению и независимое согласие на установку.
    ValueTask<bool> CheckForUpdatesAsync();
    ValueTask<bool> InstallUpdateAsync();
    ValueTask<bool> RunAutomaticUpdatesAsync() => ValueTask.FromResult(false);
    ValueTask<bool> PreviewSoundAsync(string soundName);
    /// <summary>Обратная связь по лучшим усилиям для успешно сохраненного явного переключателя
    /// автоматического переключения.</summary>
    void PlayAutoSwitchCue(SettingsSnapshot settings) { }
}

/// <summary>
/// Выбор файла, выбранный пользователем. Null при чтении или false при записи означает отмену пользователем.
/// Другие ошибки вызывают исключения. Импорт возвращает оригинальные байты UTF-8.
/// Хост сохраняет эти байты стабильными до завершения ожидаемой операции.
/// </summary>
public interface ISettingsFiles
{
    ValueTask<ReadOnlyMemory<byte>?> ReadBackupAsync();
    ValueTask<bool> WriteBackupAsync(string json);
}

/// <summary>
/// Отправляет неблокирующий обратный вызов в поток пользовательского интерфейса. Создаёт и вызывает
/// модели представления на этом потоке, с контекстом асинхронного продолжения.
/// </summary>
public interface IUiDispatcher
{
    void Post(Action action);
}
