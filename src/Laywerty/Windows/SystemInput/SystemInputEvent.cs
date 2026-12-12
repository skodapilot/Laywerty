namespace Laywerty.Windows.SystemInput;

/// <summary>
/// Одно преобразованное событие клавиатуры из низкоуровневого перехвата. Содержит исходный виртуальный код
/// клавиши, признаки нажатия и подстановки, снимок удерживаемых модификаторов из таблицы состояния клавиш,
/// состояние Caps Lock и заранее определённые признаки специальных клавиш, а также необязательный
/// преобразованный символ. Флаги <c>Backspace</c>/<c>Space</c>/<c>Enter</c>/<c>Tab</c> заполняются вызывающей
/// стороной по виртуальному коду; классификатор использует их напрямую без повторного определения констант
/// виртуальных клавиш.
/// </summary>
public readonly record struct SystemInputEvent(
    int VirtualKey,
    bool IsDown,
    bool IsInjected,
    bool Control,
    bool Alt,
    bool Win,
    bool Shift,
    bool CapsLock,
    bool Backspace,
    bool Space,
    bool Enter,
    bool Tab,
    char? Text)
{
    /// <summary>Событие собственной подстановки ранее принятого решения.</summary>
    public bool IsOwnCorrection { get; init; }

    /// <summary>Действие мышью, способное изменить позицию ввода; координаты не передаются.</summary>
    public bool IsPointerAction { get; init; }

    internal long? HookTimestamp { get; init; }
    internal (nint Window, nint FocusWindow)? HookShiftTarget { get; init; }
}
