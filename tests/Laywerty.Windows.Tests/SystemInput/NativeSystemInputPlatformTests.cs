using System.Reflection;
using System.Runtime.InteropServices;
using Laywerty.Windows.SystemInput;

namespace Laywerty.Windows.Tests.SystemInput;

public sealed class NativeSystemInputPlatformTests
{
    [Fact]
    public void WindowStyleReadHandlesInvalidWindowInNativeProcess()
    {
        Assert.Equal(0, NativeSystemInputPlatform.ReadWindowStyle(0));
    }

    [Fact]
    public void ExecutableNameIsFullFileNameOfProcess()
    {
        string expected = Path.GetFileName(Environment.ProcessPath!).ToLowerInvariant();
        Assert.Equal(expected, NativeSystemInputPlatform.ExecutableNameOf((uint)Environment.ProcessId));
    }

    [Fact]
    public void NativeInputLayoutMatchesProcessBitness()
    {
        var input = typeof(NativeSystemInputPlatform).GetNestedType("INPUT", BindingFlags.NonPublic)!;
        Assert.Equal(Environment.Is64BitProcess ? 40 : 28, Marshal.SizeOf(input));
    }
}
