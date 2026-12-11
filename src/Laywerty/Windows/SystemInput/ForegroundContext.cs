namespace Laywerty.Windows.SystemInput;

/// <summary>
/// Снимок активного окна и процесса, который рассматривает система пути ввода. <see cref="ExecutableName"/>
/// содержит <see cref="Laywerty.Core.Settings.AppIdentity"/> процесса или null, когда его невозможно
/// получить; <see cref="IsSameProcess"/> равен true, если
/// <see cref="ProcessId"/> совпадает с ID хост-процесса. Идентичность отслеживания — это окно, процесс,
/// фокусированный элемент управления и дескриптор раскладки клавиатуры; остальные поля являются сигналами
/// отказа, а не идентичностью.
/// </summary>
public readonly record struct ForegroundContext(
    nint Window,
    uint ProcessId,
    string? ExecutableName,
    nint FocusWindow,
    nint LayoutHandle,
    bool IsPasswordField,
    bool IsElevated,
    bool IsSameProcess);