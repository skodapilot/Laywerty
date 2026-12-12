using Laywerty.Core;
using Laywerty.Core.Settings;
using Laywerty.Windows.Layouts;

namespace Laywerty.Windows.Tests.Layouts;

public class WindowsLayoutTests
{
    private static KeyboardLayoutSnapshot Us(nint handle) => new(handle, 0x0409,
        "`1234567890-=qwertyuiop[]asdfghjkl;'\\zxcvbnm,./\\ ",
        "~!@#$%^&*()_+QWERTYUIOP{}ASDFGHJKL:\"|ZXCVBNM<>?| ",
        "`1234567890-=QWERTYUIOP[]ASDFGHJKL;'\\ZXCVBNM,./\\ ",
        "~!@#$%^&*()_+qwertyuiop{}asdfghjkl:\"|zxcvbnm<>?| ");

    private static KeyboardLayoutSnapshot Uk(nint handle) => new(handle, 0x0809,
        "`1234567890-=qwertyuiop[]asdfghjkl;'#zxcvbnm,./\\ ",
        "¬!\"£$%^&*()_+QWERTYUIOP{}ASDFGHJKL:@~ZXCVBNM<>?| ",
        "`1234567890-=QWERTYUIOP[]ASDFGHJKL;'#ZXCVBNM,./\\ ",
        "¬!\"£$%^&*()_+qwertyuiop{}asdfghjkl:@~zxcvbnm<>?| ");

    private static KeyboardLayoutSnapshot Russian(nint handle) => new(handle, 0x0419,
        "ё1234567890-=йцукенгшщзхъфывапролджэ\\ячсмитьбю.\\ ",
        "Ё!\"№;%:?*()_+ЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭ/ЯЧСМИТЬБЮ,/ ",
        "Ё1234567890-=ЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭ\\ЯЧСМИТЬБЮ.\\ ",
        "ё!\"№;%:?*()_+йцукенгшщзхъфывапролджэ/ячсмитьбю,/ ");

    [Fact]
    public void InstalledProjectionsIdentifyStandardLayoutsIndependentlyOfHandles()
    {
        var platform = new FakePlatform { Installed = [Us(101), Uk(102), Russian(103)], Current = 102 };
        var service = new WindowsLayoutService(platform);

        Assert.Collection(service.GetInstalledLayouts(),
            layout => AssertLayout(layout, "windows:us", Language.English),
            layout => AssertLayout(layout, "windows:uk", Language.English),
            layout => AssertLayout(layout, "windows:ru", Language.Russian));
        Assert.Equal("windows:uk", service.GetCurrentLayout()?.Id);

        platform.Installed = [Us(201), Uk(202), Russian(203)];
        platform.Current = 203;
        Assert.Equal("windows:ru", service.GetCurrentLayout()?.Id);
    }

    [Fact]
    public void BackgroundLayoutRequestSkipsAnUnsupportedLayoutWithTheSameLanguageId()
    {
        var platform = new FakePlatform
        {
            Installed = [Us(101) with { Unshifted = null }, Us(102), Russian(103)]
        };
        var service = new WindowsLayoutService(platform);

        Assert.Equal((nint)102, service.ResolveInstalledHandle(LayoutProjection.UsId));

        platform.Installed = [Us(101) with { Unshifted = null }, Russian(103)];
        Assert.Null(service.ResolveInstalledHandle(LayoutProjection.UsId));

        platform.Installed = [Us(101), Us(102), Russian(103)];
        Assert.Null(service.ResolveInstalledHandle(LayoutProjection.UsId));
        Assert.Empty(platform.Activations);
    }

    [Fact]
    public void UnsupportedAndDuplicateProjectionsAreLabeledWithoutSelectableIdentifiers()
    {
        var platform = new FakePlatform
        {
            Installed = [Us(101), Us(102), Uk(103) with { Shifted = null },
                Russian(104) with { LanguageId = 0x0409 }, Russian(105)],
            Current = 102
        };
        var service = new WindowsLayoutService(platform);

        Assert.Collection(service.GetInstalledLayouts(),
            layout => AssertUnselectable(layout, LayoutSupport.Ambiguous),
            layout => AssertUnselectable(layout, LayoutSupport.Ambiguous),
            layout => AssertUnselectable(layout, LayoutSupport.Unsupported),
            layout => AssertUnselectable(layout, LayoutSupport.Unsupported),
            layout => AssertLayout(layout, "windows:ru", Language.Russian));
        AssertUnselectable(Assert.IsType<LayoutDescriptor>(service.GetCurrentLayout()), LayoutSupport.Ambiguous);
        Assert.Equal(LayoutSelectionResult.Unavailable, service.SelectLayout("windows:us"));
        Assert.Empty(platform.Activations);
    }

    [Theory]
    [InlineData("windows:us", "windows:ru", "Ghbdtn, Vbh! `~@#$%^&*()[]{};:'\"<>?", "Приветб Мир! ёЁ\"№;%:?*()хъХЪжЖэЭБЮ,")]
    [InlineData("windows:ru", "windows:us", "Привет, Мир! ёЁ№", "Ghbdtn? Vbh! `~#")]
    [InlineData("windows:uk", "windows:ru", "Ghbdtn? £\"¬@#~\\|", "Привет, №\"ЁЭ\\/\\/")]
    [InlineData("windows:ru", "windows:uk", "Ёж, мир №\"Э", "¬;? vbh £\"@")]
    [InlineData("windows:us", "windows:ru", "0123 \t\n🙂 é", "0123 \t\n🙂 é")]
    public void SuppliedTextPreservesCaseAndConvertsPunctuationByPosition(
        string source, string target, string text, string expected)
    {
        Assert.True(LayoutProjection.TryConvertText(source, target, text, out string? converted));
        Assert.Equal(expected, converted);
    }

    [Theory]
    [InlineData("windows:us", "windows:uk", "\\")]
    [InlineData("windows:ru", "windows:uk", "/")]
    [InlineData("windows:ru", "unknown", "привет")]
    public void AmbiguousTextOrUnsupportedLayoutDoesNotProduceAGuessedReplacement(
        string source, string target, string text)
    {
        Assert.False(LayoutProjection.TryConvertText(source, target, text, out string? converted));
        Assert.Null(converted);
    }

    [Fact]
    public void ExplicitPhysicalPositionsDisambiguateIsoAndAnsiKeysAndPreserveShiftAndCaps()
    {
        PhysicalKeyPosition[] positions =
        [
            new(0x2B), new(0x56), new(0x2B, Shifted: true), new(0x56, Shifted: true),
            new(0x39), new(0x10, CapsLock: true), new(0x10, Shifted: true, CapsLock: true),
            new(0x29, CapsLock: true)
        ];

        Assert.True(LayoutProjection.TryProjectPositions("windows:uk", positions, out var uk));
        Assert.Equal("#\\~| Qq`", uk);
        Assert.True(LayoutProjection.TryProjectPositions("windows:ru", positions, out var ru));
        Assert.Equal("\\\\// ЙйЁ", ru);
        Assert.False(LayoutProjection.TryProjectPositions("windows:ru", [new(0x3B)], out var unsupported));
        Assert.Null(unsupported);
    }

    [Fact]
    public void ActivePairUsesPreferencesWhenMultipleLayoutsExistAndAutomaticallyResolvesUniqueLayouts()
    {
        var platform = new FakePlatform { Installed = [Us(101), Uk(102), Russian(103)] };
        var service = new WindowsLayoutService(platform);
        var settings = new SwitcherSettings { ActiveLayoutIds = ["windows:ru", "windows:uk"] };

        Assert.Equal(new[] { "windows:ru", "windows:uk" }, service.ResolveActiveLayouts(settings).Select(layout => layout.Id));
        platform.Installed = [Us(101), Russian(103)];
        Assert.Equal(new[] { "windows:ru", "windows:us" }, service.ResolveActiveLayouts(settings).Select(layout => layout.Id));
        Assert.Equal(new[] { "windows:ru", "windows:uk" }, settings.ActiveLayoutIds);
        settings.ActiveLayoutIds = [];
        Assert.Equal(new[] { "windows:us", "windows:ru" }, service.ResolveActiveLayouts(settings).Select(layout => layout.Id));

        platform.Installed = [Us(101), Uk(102), Russian(103)];
        settings.ActiveLayoutIds = ["windows:uk"];
        Assert.Equal(new[] { "windows:uk", "windows:ru" }, service.ResolveActiveLayouts(settings).Select(layout => layout.Id));
        settings.ActiveLayoutIds = ["windows:us", "windows:uk"];
        Assert.Empty(service.ResolveActiveLayouts(settings));
        settings.ActiveLayoutIds = ["windows:ru", "windows:ru"];
        Assert.Empty(service.ResolveActiveLayouts(settings));
        settings.ActiveLayoutIds = [];
        Assert.Empty(service.ResolveActiveLayouts(settings));
        Assert.Empty(platform.Activations);
    }

    [Fact]
    public void ExplicitSelectionUsesFreshHandleAndConfirmsReadBack()
    {
        var platform = new FakePlatform { Installed = [Us(101), Russian(102)], Current = 101 };
        var service = new WindowsLayoutService(platform);
        Assert.Equal("windows:ru", service.GetInstalledLayouts()[1].Id);

        platform.Installed = [Us(101), Russian(202)];
        Assert.Equal(LayoutSelectionResult.Confirmed, service.SelectLayout("windows:ru", out bool changed));
        Assert.True(changed);
        Assert.Equal(new nint[] { 202 }, platform.Activations);
        Assert.Equal("windows:ru", service.GetCurrentLayout()?.Id);
        Assert.Equal(LayoutSelectionResult.Confirmed, service.SelectLayout("windows:ru", out changed));
        Assert.False(changed);
        Assert.Single(platform.Activations);
    }

    [Fact]
    public void MissingLayoutAndUnknownCurrentDoNotCauseActivation()
    {
        var platform = new FakePlatform { Installed = [Us(101)], Current = 101 };
        var service = new WindowsLayoutService(platform);

        Assert.Equal(LayoutSelectionResult.Unavailable, service.SelectLayout("windows:ru"));
        Assert.Equal(LayoutSelectionResult.Unavailable, service.SelectLayout("101"));
        platform.Current = 0;
        Assert.Null(service.GetCurrentLayout());
        Assert.Equal(LayoutSelectionResult.Indeterminate, service.SelectLayout("windows:us"));
        Assert.Empty(platform.Activations);
    }

    [Theory]
    [InlineData(false, 101, LayoutSelectionResult.Failed)]
    [InlineData(false, 102, LayoutSelectionResult.Indeterminate)]
    [InlineData(true, 101, LayoutSelectionResult.Indeterminate)]
    [InlineData(true, 0, LayoutSelectionResult.Indeterminate)]
    public void ActivationFailureOrUnconfirmedReadBackIsNeverReportedAsSuccess(
        bool accepted, int resultingHandle, LayoutSelectionResult expected)
    {
        var platform = new FakePlatform { Installed = [Us(101), Russian(102)], Current = 101 };
        platform.OnActivate = _ => { platform.Current = resultingHandle; return accepted; };
        var service = new WindowsLayoutService(platform);

        Assert.Equal(expected, service.SelectLayout("windows:ru", out bool changed));
        Assert.False(changed);
        Assert.Equal(new nint[] { 102 }, platform.Activations);
    }

    [Fact]
    public void LayoutDisappearingDuringSelectionCannotBeConfirmed()
    {
        var platform = new FakePlatform { Installed = [Us(101), Russian(102)], Current = 101 };
        platform.OnActivate = handle =>
        {
            platform.Current = handle;
            platform.Installed = [Us(101)];
            return true;
        };
        var service = new WindowsLayoutService(platform);

        Assert.Equal(LayoutSelectionResult.Indeterminate, service.SelectLayout("windows:ru"));
        Assert.Null(service.GetCurrentLayout());
    }

    [Fact]
    public void LayoutWithDifferentCapsLockBehaviorIsUnsupported()
    {
        var platform = new FakePlatform { Installed = [Us(101) with { CapsLock = Us(101).Unshifted }] };
        var service = new WindowsLayoutService(platform);

        AssertUnselectable(Assert.Single(service.GetInstalledLayouts()), LayoutSupport.Unsupported);
        Assert.Equal(LayoutSelectionResult.Unavailable, service.SelectLayout("windows:us"));
        Assert.Empty(platform.Activations);
    }

    [Fact]
    public void FailedOrInconsistentEnumerationIsIndeterminate()
    {
        var platform = new FakePlatform { Installed = null, Current = 101 };
        var service = new WindowsLayoutService(platform);

        Assert.Empty(service.GetInstalledLayouts());
        Assert.Null(service.GetCurrentLayout());
        Assert.Equal(LayoutSelectionResult.Indeterminate, service.SelectLayout("windows:us"));
        platform.Installed = [Us(101), Russian(101)];
        Assert.Equal(LayoutSelectionResult.Indeterminate, service.SelectLayout("windows:us"));
        Assert.Empty(platform.Activations);
    }

    [Fact]
    public void CurrentLayoutChangingDuringEnumerationPreventsSelection()
    {
        var platform = new FakePlatform { Installed = [Us(101), Uk(102), Russian(103)], Current = 101 };
        platform.OnEnumerate = () => platform.Current = 102;
        var service = new WindowsLayoutService(platform);

        Assert.Equal(LayoutSelectionResult.Indeterminate, service.SelectLayout("windows:ru"));
        Assert.Empty(platform.Activations);
    }

    [Fact]
    public void ChangedProjectionOnSameHandleDoesNotConfirmFailedActivationAsUnchanged()
    {
        var platform = new FakePlatform
        {
            Installed = [Us(101) with { Unshifted = null }, Russian(102)],
            Current = 101
        };
        platform.OnActivate = _ =>
        {
            platform.Installed = [Us(101) with { Shifted = null }, Russian(102)];
            return false;
        };
        var service = new WindowsLayoutService(platform);

        Assert.Equal(LayoutSelectionResult.Indeterminate, service.SelectLayout("windows:ru"));
    }

    private static void AssertLayout(LayoutDescriptor layout, string id, Language language)
    {
        Assert.Equal(id, layout.Id);
        Assert.Equal(language, layout.Language);
        Assert.Equal(LayoutSupport.Supported, layout.Support);
    }

    private static void AssertUnselectable(LayoutDescriptor layout, LayoutSupport support)
    {
        Assert.Null(layout.Id);
        Assert.Equal(support, layout.Support);
        Assert.Contains(support.ToString(), layout.DisplayName, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FakePlatform : IWindowsLayoutPlatform
    {
        public IReadOnlyList<KeyboardLayoutSnapshot>? Installed { get; set; } = [];
        public nint Current { get; set; }
        public List<nint> Activations { get; } = [];
        public Func<nint, bool>? OnActivate { get; set; }
        public Action? OnEnumerate { get; set; }

        public IReadOnlyList<KeyboardLayoutSnapshot>? GetInstalledLayouts()
        {
            OnEnumerate?.Invoke();
            return Installed;
        }
        public nint GetCurrentLayout() => Current;
        public bool TryActivateLayout(nint handle)
        {
            Activations.Add(handle);
            if (OnActivate is not null)
                return OnActivate(handle);
            Current = handle;
            return true;
        }
    }
}
