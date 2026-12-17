using Laywerty.Windows.SystemInput;

namespace Laywerty.Windows.Tests.SystemInput;

public class SystemInputModifierStateTests
{
    [Theory]
    [InlineData(0x10, 0xA0, 0xA1, 0)]
    [InlineData(0x11, 0xA2, 0xA3, 1)]
    [InlineData(0x12, 0xA4, 0xA5, 2)]
    [InlineData(0, 0x5B, 0x5C, 3)]
    public void ReleasingOneSideKeepsTheOtherSideActive(int aggregate, int left, int right, int modifier)
    {
        var state = new SystemInputHook.ModifierState();
        var keyboard = new byte[256];

        Assert.True(state.Update(left, true, keyboard));
        Assert.True(state.Update(right, true, keyboard));
        Assert.True(state.Update(left, false, keyboard));

        Assert.True(IsActive(state, modifier));
        Assert.Equal(0x00, keyboard[left]);
        Assert.Equal(0x80, keyboard[right]);
        if (aggregate != 0)
            Assert.Equal(0x80, keyboard[aggregate]);

        Assert.True(state.Update(right, false, keyboard));
        Assert.False(IsActive(state, modifier));
        if (aggregate != 0)
            Assert.Equal(0x00, keyboard[aggregate]);
    }

    [Fact]
    public void GenericControlCanBeObservedWithoutClearingPhysicalControl()
    {
        var state = new SystemInputHook.ModifierState();
        var keyboard = new byte[256];

        state.Update(0xA3, true, keyboard);
        state.Update(0x11, true, keyboard);
        state.Update(0x11, false, keyboard);

        Assert.True(state.Control);
        Assert.Equal(0x80, keyboard[0x11]);

        state.Update(0xA3, false, keyboard);
        Assert.False(state.Control);
        Assert.Equal(0x00, keyboard[0x11]);
    }

    private static bool IsActive(SystemInputHook.ModifierState state, int modifier) =>
        modifier switch
        {
            0 => state.Shift,
            1 => state.Control,
            2 => state.Alt,
            3 => state.Win,
            _ => throw new ArgumentOutOfRangeException(nameof(modifier))
        };
}
