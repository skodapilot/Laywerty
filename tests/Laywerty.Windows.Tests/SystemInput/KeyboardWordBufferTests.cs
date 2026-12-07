using Laywerty.Windows.SystemInput;

namespace Laywerty.Windows.Tests.SystemInput;

public class KeyboardWordBufferTests
{
    [Fact]
    public void AppendAccumulatesAndBoundarySetsAfterSpace()
    {
        var buffer = new KeyboardWordBuffer();

        buffer.Append('h');
        buffer.Append('i');

        Assert.Equal("hi", buffer.Word);
        Assert.False(buffer.AfterSpace);

        buffer.Boundary();

        Assert.True(buffer.AfterSpace);
    }

    [Fact]
    public void BackspaceRemovesLastCharAndRejectsWhenEmpty()
    {
        var buffer = new KeyboardWordBuffer();

        buffer.Append('a');
        buffer.Append('b');
        buffer.Backspace();

        Assert.Equal("a", buffer.Word);

        buffer.Backspace();

        Assert.Equal("", buffer.Word);

        buffer.Backspace();

        Assert.True(buffer.Rejected);
    }

    [Fact]
    public void BoundaryClearsOnEmptyAndDoubleBoundary()
    {
        var buffer = new KeyboardWordBuffer();

        buffer.Boundary();

        Assert.False(buffer.AfterSpace);
        Assert.Equal("", buffer.Word);

        buffer.Append('a');
        buffer.Boundary();

        Assert.True(buffer.AfterSpace);

        buffer.Boundary();

        Assert.False(buffer.AfterSpace);
        Assert.Equal("", buffer.Word);
    }

    [Fact]
    public void RejectSuppressesFurtherAppendsUntilClear()
    {
        var buffer = new KeyboardWordBuffer();

        buffer.Append('a');
        buffer.Reject();

        Assert.True(buffer.Rejected);
        Assert.Equal("", buffer.Word);

        buffer.Append('b');

        Assert.Equal("", buffer.Word);

        buffer.Clear();
        buffer.Append('c');

        Assert.Equal("c", buffer.Word);
        Assert.False(buffer.Rejected);
    }

    [Fact]
    public void ReplaceCapturesBeforeOnlyWhenAutomatic()
    {
        var buffer = new KeyboardWordBuffer();

        buffer.Append('a');
        buffer.Append('b');
        buffer.Replace("cd", automatic: true);

        Assert.Equal("cd", buffer.Word);
        Assert.Equal("ab", buffer.Before);
        Assert.True(buffer.Automatic);

        buffer.Replace("x", automatic: false);

        Assert.Equal("x", buffer.Word);
        Assert.Equal("", buffer.Before);
        Assert.False(buffer.Automatic);
    }

    [Fact]
    public void AppendAtMaxLengthRejects()
    {
        var buffer = new KeyboardWordBuffer();

        for (int index = 0; index < KeyboardWordBuffer.MaxLength; index++)
            buffer.Append('a');

        Assert.Equal(new string('a', KeyboardWordBuffer.MaxLength), buffer.Word);

        buffer.Append('b');

        Assert.True(buffer.Rejected);
        Assert.Equal("", buffer.Word);
    }
}