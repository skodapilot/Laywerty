using Laywerty.Windows.Layouts;

namespace Laywerty.Windows.Tests.SystemInput;

public class ResolveLayoutTests
{
    private static KeyboardLayoutSnapshot Us(nint handle) => new(handle, 0x0409,
        "`1234567890-=qwertyuiop[]asdfghjkl;'\\zxcvbnm,./\\ ",
        "~!@#$%^&*()_+QWERTYUIOP{}ASDFGHJKL:\"|ZXCVBNM<>?| ",
        "`1234567890-=QWERTYUIOP[]ASDFGHJKL;'\\ZXCVBNM,./\\ ",
        "~!@#$%^&*()_+qwertyuiop{}asdfghjkl:\"|zxcvbnm<>?| ");

    private static KeyboardLayoutSnapshot Russian(nint handle) => new(handle, 0x0419,
        "ё1234567890-=йцукенгшщзхъфывапролджэ\\ячсмитьбю.\\ ",
        "Ё!\"№;%:?*()_+ЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭ/ЯЧСМИТЬБЮ,/ ",
        "Ё1234567890-=ЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭ\\ЯЧСМИТЬБЮ.\\ ",
        "ё!\"№;%:?*()_+йцукенгшщзхъфывапролджэ/ячсмитьбю,/ ");

    [Fact]
    public void ResolveKnownHandleReturnsDescriptor()
    {
        var platform = new FakePlatform { Installed = [Us(101), Russian(102)] };
        var service = new WindowsLayoutService(platform);

        var resolved = service.ResolveLayout(101);

        Assert.NotNull(resolved);
        Assert.Equal("windows:us", resolved.Id);
    }

    [Fact]
    public void ResolveUnknownHandleReturnsNull()
    {
        var platform = new FakePlatform { Installed = [Us(101), Russian(102)] };
        var service = new WindowsLayoutService(platform);

        Assert.Null(service.ResolveLayout(0));
        Assert.Null(service.ResolveLayout(1));
        Assert.Null(service.ResolveLayout(999));
    }

    [Fact]
    public void ResolveAmbiguousProjectionHasNullId()
    {
        var platform = new FakePlatform { Installed = [Us(101), Us(102)] };
        var service = new WindowsLayoutService(platform);

        var resolved = service.ResolveLayout(101);

        Assert.NotNull(resolved);
        Assert.Null(resolved.Id);
    }

    private sealed class FakePlatform : IWindowsLayoutPlatform
    {
        public IReadOnlyList<KeyboardLayoutSnapshot>? Installed { get; set; } = [];

        public IReadOnlyList<KeyboardLayoutSnapshot>? GetInstalledLayouts() => Installed;
        public nint GetCurrentLayout() => 0;
        public bool TryActivateLayout(nint handle) =>
            throw new NotSupportedException("Not used by ResolveLayout tests.");
    }
}