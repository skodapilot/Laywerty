using Laywerty.Windows.SystemInput;

namespace Laywerty.Windows.Tests.SystemInput;

public class SystemInputEventClassifierTests
{
    private const int VirtualKeyBackspace = 0x08;
    private const int VirtualKeyTab = 0x09;
    private const int VirtualKeyEnter = 0x0D;
    private const int VirtualKeySpace = 0x20;
    private const int VirtualKeyDelete = 0x2E;
    private const int VirtualKeyLeftShift = 0xA0;
    private const int VirtualKeyLeftControl = 0xA2;
    private const int VirtualKeyLeftAlt = 0xA4;

    private readonly SystemInputEventClassifier classifier = new();

    [Fact]
    public void IgnoresSelfInjectedEvents()
    {
        // Внедренные события проходят независимо от любых других полей, включая несоответствующий снимок
        // модификаторов
        // и переведенный символ.
        var injected = Key(virtualKey: 0x41, isInjected: true, shift: true, text: 'a');

        Assert.Equal(SystemInputAction.Pass, classifier.Classify(injected));
    }

    [Fact]
    public void ClassifiesLetterAsText()
    {
        var letter = Key(virtualKey: 0x41, text: 'a');

        Assert.Equal(SystemInputAction.Text, classifier.Classify(letter));
    }

    [Theory]
    [InlineData('Е', false)]
    [InlineData('е', true)]
    [InlineData('A', false)]
    public void ShiftLetterIsText(char letter, bool capsLock)
    {
        var key = Key(virtualKey: 0x54, shift: true, capsLock: capsLock, text: letter);

        Assert.Equal(SystemInputAction.Text, classifier.Classify(key));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void ShiftWithOtherModifierRejectsText(bool control, bool alt, bool win)
    {
        var key = Key(virtualKey: 0x54, shift: true, control: control, alt: alt, win: win, text: 'Е');

        Assert.Equal(SystemInputAction.LayoutModifier, classifier.Classify(key));
    }

    [Fact]
    public void SpaceAsBoundary()
    {
        var space = Key(virtualKey: VirtualKeySpace, space: true);

        Assert.Equal(SystemInputAction.Boundary, classifier.Classify(space));
    }

    [Fact]
    public void BackspaceAsBackspace()
    {
        var backspace = Key(virtualKey: VirtualKeyBackspace, backspace: true);

        Assert.Equal(SystemInputAction.Backspace, classifier.Classify(backspace));
    }

    [Fact]
    public void EnterAndTabReset()
    {
        var enter = Key(virtualKey: VirtualKeyEnter, enter: true);
        var tab = Key(virtualKey: VirtualKeyTab, tab: true);

        Assert.Equal(SystemInputAction.Reset, classifier.Classify(enter));
        Assert.Equal(SystemInputAction.Reset, classifier.Classify(tab));
    }

    [Fact]
    public void ControlAltChordIsChord()
    {
        var control = Key(virtualKey: VirtualKeyLeftControl, control: true);
        var alt = Key(virtualKey: VirtualKeyLeftAlt, alt: true);

        Assert.Equal(SystemInputAction.Chord, classifier.Classify(control));
        Assert.Equal(SystemInputAction.Chord, classifier.Classify(alt));
    }

    [Fact]
    public void ShiftBackspaceIsNotBoundary()
    {
        // Нажатие клавиши backspace при удерживаемом Shift является нажатием модификатора раскладки,
        // никогда не границей, поскольку проверка модификаторов происходит до проверки Backspace/Space.
        var shiftBackspace = Key(virtualKey: VirtualKeyBackspace, backspace: true, shift: true);

        Assert.Equal(SystemInputAction.LayoutModifier, classifier.Classify(shiftBackspace));
        Assert.NotEqual(SystemInputAction.Boundary, classifier.Classify(shiftBackspace));
    }

    [Fact]
    public void UnknownKeyResets()
    {
        // Неизвестная клавиша, не являющаяся модификатором, не содержит переведенного текста и ни одного
        // специального флага; она прерывает формирование слова, соответствуя поведению Master Keyboard при
        // сбросе по неизвестной клавише.
        var unknown = Key(virtualKey: VirtualKeyDelete);

        Assert.Equal(SystemInputAction.Reset, classifier.Classify(unknown));
    }

    private static SystemInputEvent Key(
        int virtualKey,
        bool isDown = true,
        bool isInjected = false,
        bool control = false,
        bool alt = false,
        bool win = false,
        bool shift = false,
        bool capsLock = false,
        bool backspace = false,
        bool space = false,
        bool enter = false,
        bool tab = false,
        char? text = null) =>
        new(virtualKey, isDown, isInjected, control, alt, win, shift, capsLock,
            backspace, space, enter, tab, text);
}
