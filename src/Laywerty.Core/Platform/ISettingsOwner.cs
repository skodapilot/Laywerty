using Laywerty.Core.Settings;

namespace Laywerty.Core.Platform;

/// <summary>
/// Владелец сериализует управление настройками, чтение независимых снимков,
/// удаление слов из локального словаря, резервное копирование и явное сохранение.
/// Вызывающие стороны не должны удерживать или непосредственно изменять рабочую модель либо хранилища
/// владельца.
/// </summary>
public interface ISettingsOwner
{
    bool IsAutoSwitchEnabled { get; }
    event EventHandler? StateChanged;
    ValueTask RefreshAsync();

    ValueTask<SettingsSnapshot> GetSettingsSnapshotAsync();

    /// <summary>
    /// Выполняет синхронное предварительно проверенное изменение под блокировкой владельца. Не сохраняет
    /// данные и не изменяет состояние внутреннего режима. Обратный вызов не должен захватывать рабочую
    /// модель, выбрасывать исключения при обычных ошибках проверки или вызывать другие команды управления.
    /// </summary>
    ValueTask UpdateSettingsAsync(Action<SwitcherSettings> update);
    ValueTask DeleteWordAsync(string word, Language language);
    ValueTask ClearWordsAsync();
    ValueTask<BackupImportResult> ImportBackupAsync(ReadOnlyMemory<byte> json);
    ValueTask<string> ExportBackupAsync();

    /// <summary>
    /// Сохраняет текущие настройки и хранилища обучения в порядке владельца. Сбой может оставить примененные
    /// изменения в памяти
    /// и частично сохраненные файлы.
    /// </summary>
    ValueTask SaveAsync();
}
