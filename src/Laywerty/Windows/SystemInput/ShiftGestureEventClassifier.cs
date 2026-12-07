using Laywerty.Core.Correction;

namespace Laywerty.Windows.SystemInput;

/// <summary>
/// Отображает переведённое наблюдение с клавиатуры в событие жеста Shift,
/// которое управляет конечным автоматом цикла сдвига движка коррекции.
/// Чистая и безсостоятельная: инъецированные наблюдения не связаны с жестами;
/// левые/правые нажатия Shift отображаются как специальные виды, нажатия Ctrl/Alt/Win
/// отображаются как <see cref="ShiftGestureEventKind.OtherModifier"/>,
/// любое другое нажатие клавиши — как <see cref="ShiftGestureEventKind.KeyPressed"/>,
/// а любое другое наблюдение (не Shift-отпускания, Ctrl/Alt/Win отпускания) — возвращает <c>null</c>.
/// Переход сдвига содержит
/// <see cref="ShiftGestureEvent.HasDisqualifyingModifier"/> при одновременном удержании Ctrl/Alt/Win;
/// <c>OtherModifier</c> содержит его, когда сам Shift удержан, обозначая конфликтующий хорд.
/// </summary>
public sealed class ShiftGestureEventClassifier
{
    private const int VirtualKeyControl = 0x11;
    private const int VirtualKeyAlt = 0x12;
    private const int VirtualKeyLeftShift = 0xA0;
    private const int VirtualKeyRightShift = 0xA1;
    private const int VirtualKeyLeftControl = 0xA2;
    private const int VirtualKeyRightControl = 0xA3;
    private const int VirtualKeyLeftAlt = 0xA4;
    private const int VirtualKeyRightAlt = 0xA5;
    private const int VirtualKeyLeftWin = 0x5B;
    private const int VirtualKeyRightWin = 0x5C;

    /// <summary>Классифицирует одно наблюдение; <c>null</c> означает, что оно не связано с жестом.</summary>
    public ShiftGestureEvent? Classify(SystemInputEvent e)
    {
        if (e.IsInjected)
            return null;

        switch (e.VirtualKey)
        {
            case VirtualKeyLeftShift:
                return new ShiftGestureEvent(
                    e.IsDown ? ShiftGestureEventKind.LeftShiftDown : ShiftGestureEventKind.LeftShiftUp,
                    HasDisqualifyingModifier(e));
            case VirtualKeyRightShift:
                return new ShiftGestureEvent(
                    e.IsDown ? ShiftGestureEventKind.RightShiftDown : ShiftGestureEventKind.RightShiftUp,
                    HasDisqualifyingModifier(e));
        }

        if (IsOtherModifierKey(e.VirtualKey))
        {
            return e.IsDown
                ? new ShiftGestureEvent(ShiftGestureEventKind.OtherModifier, e.Shift)
                : null;
        }

        return e.IsDown
            ? new ShiftGestureEvent(ShiftGestureEventKind.KeyPressed)
            : null;
    }

    /// <summary>Переход с нажатием Shift не является действительным, если одновременно удерживается
    /// ctrl/alt/win.</summary>
    private static bool HasDisqualifyingModifier(SystemInputEvent e) => e.Control || e.Alt || e.Win;

    private static bool IsOtherModifierKey(int virtualKey) =>
        virtualKey is VirtualKeyControl or VirtualKeyLeftControl or VirtualKeyRightControl
            or VirtualKeyAlt or VirtualKeyLeftAlt or VirtualKeyRightAlt
            or VirtualKeyLeftWin or VirtualKeyRightWin;
}
