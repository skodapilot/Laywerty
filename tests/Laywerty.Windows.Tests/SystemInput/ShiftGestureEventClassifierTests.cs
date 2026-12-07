using Laywerty.Core.Correction;
using Laywerty.Windows.SystemInput;

namespace Laywerty.Windows.Tests.SystemInput;

public class ShiftGestureEventClassifierTests
{
    private const int VirtualKeyA = 0x41;
    private const int VirtualKeyCapsLock = 0x14;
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

    private readonly ShiftGestureEventClassifier classifier = new();

    [Fact]
    public void ClassifiesShiftDownUp()
    {
        AssertGesture(ShiftGestureEventKind.LeftShiftDown, false, Classify(VirtualKeyLeftShift, isDown: true));
        AssertGesture(ShiftGestureEventKind.LeftShiftUp, false, Classify(VirtualKeyLeftShift, isDown: false));
        AssertGesture(ShiftGestureEventKind.RightShiftDown, false, Classify(VirtualKeyRightShift, isDown: true));
        AssertGesture(ShiftGestureEventKind.RightShiftUp, false, Classify(VirtualKeyRightShift, isDown: false));
    }

    [Fact]
    public void ClassifiesInjectedAsNull()
    {
        // Встроенный наблюдатель не является значимым для жеста, даже если он выглядит как нажатие Shift или
        // обычное нажатие клавиши с удержанием модификатора.
        Assert.Null(Classify(VirtualKeyLeftShift, isDown: true, isInjected: true));
        Assert.Null(Classify(VirtualKeyA, isDown: true, isInjected: true, shift: true));
    }

    [Fact]
    public void ClassifiesOtherModifier()
    {
        // Нажатия Ctrl/Alt/Win считаются OtherModifier; HasDisqualifyingModifier
        // отражает, удерживается ли в это время Shift. Каждый псевдоним (общий и специфичный для
        // левой/правой) отображается одинаково.
        AssertGesture(ShiftGestureEventKind.OtherModifier, true, Classify(VirtualKeyControl, isDown: true, shift: true));
        AssertGesture(ShiftGestureEventKind.OtherModifier, false, Classify(VirtualKeyLeftControl, isDown: true));
        AssertGesture(ShiftGestureEventKind.OtherModifier, false, Classify(VirtualKeyRightControl, isDown: true));
        AssertGesture(ShiftGestureEventKind.OtherModifier, false, Classify(VirtualKeyAlt, isDown: true));
        AssertGesture(ShiftGestureEventKind.OtherModifier, true, Classify(VirtualKeyLeftAlt, isDown: true, shift: true));
        AssertGesture(ShiftGestureEventKind.OtherModifier, false, Classify(VirtualKeyRightAlt, isDown: true));
        AssertGesture(ShiftGestureEventKind.OtherModifier, false, Classify(VirtualKeyLeftWin, isDown: true));
        AssertGesture(ShiftGestureEventKind.OtherModifier, true, Classify(VirtualKeyRightWin, isDown: true, shift: true));
    }

    [Fact]
    public void ClassifiesOtherKeyAsKeyPressed()
    {
        AssertGesture(ShiftGestureEventKind.KeyPressed, false, Classify(VirtualKeyA, isDown: true));
        AssertGesture(ShiftGestureEventKind.KeyPressed, false, Classify(VirtualKeyA, isDown: true, shift: true));
        AssertGesture(ShiftGestureEventKind.KeyPressed, false, Classify(VirtualKeyCapsLock, isDown: true));
    }

    [Fact]
    public void IgnoresKeyUps()
    {
        // Отпускание клавиши, которая не является нажатием Shift, никогда не считается значимым для жеста,
        // включая обычные буквы и модификаторы Ctrl/Alt/Win.
        Assert.Null(Classify(VirtualKeyA, isDown: false));
        Assert.Null(Classify(VirtualKeyCapsLock, isDown: false));
        Assert.Null(Classify(VirtualKeyLeftControl, isDown: false));
        Assert.Null(Classify(VirtualKeyLeftWin, isDown: false));
    }

    [Fact]
    public void ShiftWithDisqualifyingModifier()
    {
        // События нажатия/отпускания Shift содержат HasDisqualifyingModifier при одновременном удержании
        // клавиши Ctrl/Alt/Win.
        AssertGesture(ShiftGestureEventKind.LeftShiftDown, true, Classify(VirtualKeyLeftShift, isDown: true, control: true));
        AssertGesture(ShiftGestureEventKind.LeftShiftUp, true, Classify(VirtualKeyLeftShift, isDown: false, alt: true));
        AssertGesture(ShiftGestureEventKind.RightShiftDown, true, Classify(VirtualKeyRightShift, isDown: true, win: true));
        AssertGesture(ShiftGestureEventKind.RightShiftUp, true, Classify(VirtualKeyRightShift, isDown: false, win: true));
    }

    private ShiftGestureEvent? Classify(
        int virtualKey,
        bool isDown = true,
        bool isInjected = false,
        bool control = false,
        bool alt = false,
        bool win = false,
        bool shift = false) =>
        classifier.Classify(new SystemInputEvent(
            virtualKey, isDown, isInjected, control, alt, win, shift,
            false, false, false, false, false, null));

    private static void AssertGesture(ShiftGestureEventKind kind, bool hasDisqualifyingModifier, ShiftGestureEvent? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(kind, actual.Value.Kind);
        Assert.Equal(hasDisqualifyingModifier, actual.Value.HasDisqualifyingModifier);
    }
}
