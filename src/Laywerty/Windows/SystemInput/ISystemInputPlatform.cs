namespace Laywerty.Windows.SystemInput;

/// <summary>
/// Синхронная граница между координатором и нативным слоем ввода Windows: прочитайте текущий контекст
/// активного окна и примените синтезированное исправление. Реализации изолируют каждый вызов Win32;
/// координатор никогда не взаимодействует с ОС напрямую.
/// </summary>
public interface ISystemInputPlatform
{
    /// <summary>Текущий контекст активного окна или null, если его невозможно получить.</summary>
    ForegroundContext? GetForegroundContext();

    /// <summary>Подтверждает, что в начале поля находится только что введённый текст указанной длины.</summary>
    bool IsAtInputStart(ForegroundContext context, int typedLength, bool allowBeforeLastCharacter = false) => false;

    /// <summary>Подтверждает доступное незапароленное поле без чтения его текста.</summary>
    bool CanLearn(ForegroundContext context) => false;

    /// <summary>Преобразует подтверждённое выделение в том же поле без буфера обмена.</summary>
    internal SelectionConversionResult ConvertSelection(ForegroundContext context, string targetLayoutId,
        Func<string, string?> convert, Func<bool> canApply) => SelectionConversionResult.Unavailable;

    /// <summary>
    /// Применяет синтезированные нажатия клавиш, описанные <paramref name="plan"/>, переключаясь на
    /// <paramref name="targetLayoutId"/> первым, если не null. Возвращает true только тогда, когда каждое
    /// событие было успешно отправлено.
    /// </summary>
    bool TryApplyInput(SystemInputPlan plan, string? targetLayoutId);

    internal bool TryApplyGuardedInput(ForegroundContext context, SystemInputPlan plan, string? targetLayoutId,
        Func<bool> canApply) => canApply() && TryApplyInput(plan, targetLayoutId);

    // Переключение только по раскладке: разрешите ID раскладки в установленный HKL и запросите его на потоке
    // активного окна. True только если переключение было успешно запрошено.
    bool TrySwitchLayout(string targetLayoutId);
}

internal enum SelectionConversionResult
{
    // Провайдер не поддерживает чтение выделения. Допустимо обычное исправление отслеживаемого слова.
    Unavailable,
    NoSelection,
    // Проверка выделения прервалась до подстановки. Можно повторить жест с тем же буфером.
    SelectionUncertain,
    // Продолжение по буферу небезопасно: выделение существует, цель изменилась или отправка не удалась.
    NotConverted,
    Converted
}
