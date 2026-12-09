namespace Laywerty.Windows.SystemInput;

/// <summary>Действие, которое классификатор назначает для переведённого наблюдения с клавиатуры.</summary>
public enum SystemInputAction
{
    Pass,
    Reject,
    Backspace,
    Boundary,
    Reset,
    Chord,
    Text,
    LayoutModifier,
    CaseModifier
}

/// <summary>
/// Сопоставляет преобразованное событие клавиатуры с действием над буфером слова по классификации
/// <c>onKeyboard</c> из Master Keyboard. Чистая функция без состояния: подставленные события и отпускания
/// клавиш пропускаются; Ctrl/Alt без удерживаемых Win/Shift — сочетание; другие модификаторы отклоняются.
/// Caps Lock не изменяет текст; Shift с буквой или завершающим знаком предложения считается обычным
/// текстовым вводом. Остальные сочетания с модификаторами отклоняются. Нажатие без модификатора классифицируется как Backspace/Boundary/Reset/Text по
/// предварительно определённым флагам; для навигации, мёртвых, функциональных и других необработанных клавиш
/// выбирается Reset.
/// </summary>
public sealed class SystemInputEventClassifier
{
    private const int VirtualKeyCapsLock = 0x14;
    private const int VirtualKeyLeftShift = 0xA0;
    private const int VirtualKeyRightShift = 0xA1;
    private const int VirtualKeyLeftControl = 0xA2;
    private const int VirtualKeyRightControl = 0xA3;
    private const int VirtualKeyLeftAlt = 0xA4;
    private const int VirtualKeyRightAlt = 0xA5;

    public SystemInputAction Classify(SystemInputEvent e, bool allowStructuredSymbols = false)
    {
        if (e.IsInjected)
            return SystemInputAction.Pass;
        if (!e.IsDown)
            return SystemInputAction.Pass;

        if (IsModifierKey(e.VirtualKey))
        {
            bool isControlOrAlt = e.VirtualKey is VirtualKeyLeftControl or VirtualKeyRightControl
                or VirtualKeyLeftAlt or VirtualKeyRightAlt;
            return isControlOrAlt && !e.Win && !e.Shift
                ? SystemInputAction.Chord
                : SystemInputAction.Reject;
        }

        if (e.Control || e.Alt || e.Win)
            return SystemInputAction.LayoutModifier;

        if (e.VirtualKey == VirtualKeyCapsLock)
            return SystemInputAction.CaseModifier;

        if (e.Shift && (e.Text is not { } character || (!char.IsLetter(character) && character is not ('.' or '!' or '?') &&
            !(allowStructuredSymbols && character is ('"' or '@' or '+' or '_' or '(' or ')' or '{' or '}')))))
            return SystemInputAction.LayoutModifier;

        if (e.Backspace)
            return SystemInputAction.Backspace;
        if (e.Space)
            return SystemInputAction.Boundary;
        if (e.Enter || e.Tab)
            return SystemInputAction.Reset;
        if (e.Text is not null)
            return SystemInputAction.Text;
        return SystemInputAction.Reset;
    }

    private static bool IsModifierKey(int virtualKey) =>
        virtualKey is VirtualKeyLeftShift or VirtualKeyRightShift
            or VirtualKeyLeftControl or VirtualKeyRightControl
            or VirtualKeyLeftAlt or VirtualKeyRightAlt;
}
