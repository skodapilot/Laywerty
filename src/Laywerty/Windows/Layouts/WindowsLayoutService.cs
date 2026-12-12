using System.Globalization;
using System.Runtime.InteropServices;
using Laywerty.Core;
using Laywerty.Core.Settings;
using Laywerty.Services;

namespace Laywerty.Windows.Layouts;

public enum LayoutSelectionResult
{
    Confirmed,
    Unavailable,
    Failed,
    Indeterminate
}

/// <summary>
/// Транзиентное наблюдение за нативными данными. Отсчеты используют фиксированный порядок основного блока,
/// определенного LayoutProjection; отсчеты со значением null указывают на неподтвержденную проекцию.
/// Дескрипторы используются только в рамках операции раскладки и никогда не должны сохраняться.
/// </summary>
public sealed record KeyboardLayoutSnapshot(nint Handle, ushort LanguageId, string? Unshifted, string? Shifted,
    string? CapsLock, string? ShiftCapsLock);

/// <summary>Синхронная платформенная граница для локали ввода вызывающего потока.</summary>
public interface IWindowsLayoutPlatform
{
    /// <summary>Возвращает null, если невозможно получить согласованный снимок установленной
    /// раскладки.</summary>
    IReadOnlyList<KeyboardLayoutSnapshot>? GetInstalledLayouts();
    nint GetCurrentLayout();
    bool TryActivateLayout(nint handle);
}

/// <summary>
/// Разрешает установленные раскладки по требованию и подтверждает явный выбор в вызывающем потоке.
/// Вызывайте синхронно на UI-потоке хоста для собственного окна.
/// </summary>
public sealed class WindowsLayoutService(IWindowsLayoutPlatform platform)
{
    private readonly IWindowsLayoutPlatform platform = platform ?? throw new ArgumentNullException(nameof(platform));

    public WindowsLayoutService() : this(new NativeWindowsLayoutPlatform()) { }

    public IReadOnlyList<LayoutDescriptor> GetInstalledLayouts() =>
        ReadLayouts()?.Select(entry => entry.Descriptor).ToArray() ?? [];

    public LayoutDescriptor? GetCurrentLayout()
    {
        nint before = platform.GetCurrentLayout();
        var layouts = ReadLayouts();
        if (before == 0 || platform.GetCurrentLayout() != before)
            return null;
        return layouts?.SingleOrDefault(entry => entry.Handle == before)?.Descriptor;
    }

    /// <summary>
    /// Разрешает установленную раскладку по ее дескриптору. Возвращает null, если
    /// дескриптор равен нулю или не входит в список установленных раскладок; неоднозначная или
    /// неподдерживаемая
    /// раскладка разрешается в дескриптор с Id, равным null.
    /// </summary>
    public LayoutDescriptor? ResolveLayout(nint handle)
    {
        if (handle is 0 or 1)
            return null;
        return ReadLayouts()?.SingleOrDefault(entry => entry.Handle == handle)?.Descriptor;
    }

    internal nint? ResolveInstalledHandle(string layoutId) =>
        ReadLayouts()?.SingleOrDefault(entry => entry.Descriptor.Id == layoutId)?.Handle;

    /// <summary>
    /// Разрешает единственную поддерживаемую раскладку каждого языка автоматически, а при наличии
    /// нескольких вариантов использует сохранённый выбор. Настройки не изменяются.
    /// </summary>
    public IReadOnlyList<LayoutDescriptor> ResolveActiveLayouts(SwitcherSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var ids = settings.ActiveLayoutIds;
        var layouts = GetInstalledLayouts().Where(layout => layout.Support == LayoutSupport.Supported).ToArray();
        string? Resolve(Language language) => LayoutPreference.Resolve(
            layouts.Where(layout => layout.Language == language).Select(layout => layout.Id!), ids);
        string? englishId = Resolve(Language.English);
        string? russianId = Resolve(Language.Russian);
        if (englishId is null || russianId is null)
            return [];

        var english = layouts.Single(layout => layout.Id == englishId);
        var russian = layouts.Single(layout => layout.Id == russianId);
        return ids.FirstOrDefault(id => id == englishId || id == russianId) == russianId
            ? [russian, english] : [english, russian];
    }

    /// <summary>
    /// Запрашивает только явно выбранный и в данный момент установленный язык. Одиночное
    /// нативное значение недостаточно; также необходимо подтвердить текущую раскладку.
    /// </summary>
    public LayoutSelectionResult SelectLayout(string layoutId) => SelectLayout(layoutId, CancellationToken.None);

    /// <summary>Отличает верифицированное изменение от подтвержденного выбора текущей раскладки.</summary>
    public LayoutSelectionResult SelectLayout(string layoutId, out bool changed) =>
        SelectLayout(layoutId, CancellationToken.None, out changed);

    /// <summary>Проверка отмены происходит после нативной предварительной проверки, но до
    /// активации.</summary>
    public LayoutSelectionResult SelectLayout(string layoutId, CancellationToken cancellationToken) =>
        SelectLayout(layoutId, cancellationToken, out _);

    private LayoutSelectionResult SelectLayout(string layoutId, CancellationToken cancellationToken, out bool changed)
    {
        changed = false;
        cancellationToken.ThrowIfCancellationRequested();
        if (LayoutProjection.Find(layoutId) is null)
            return LayoutSelectionResult.Unavailable;

        nint previous = platform.GetCurrentLayout();
        var layouts = ReadLayouts();
        if (layouts is null)
            return LayoutSelectionResult.Indeterminate;
        var target = layouts.SingleOrDefault(entry => entry.Descriptor.Id == layoutId);
        if (target is null)
            return LayoutSelectionResult.Unavailable;

        var original = layouts.SingleOrDefault(entry => entry.Handle == previous);
        if (original is null || platform.GetCurrentLayout() != previous)
            return LayoutSelectionResult.Indeterminate;
        cancellationToken.ThrowIfCancellationRequested();
        if (previous == target.Handle)
            return LayoutSelectionResult.Confirmed;

        bool accepted = platform.TryActivateLayout(target.Handle);
        nint current = platform.GetCurrentLayout();
        var after = ReadLayouts();
        if (current == 0 || platform.GetCurrentLayout() != current || after is null)
            return LayoutSelectionResult.Indeterminate;

        var observed = after.SingleOrDefault(entry => entry.Handle == current);
        if (accepted && current == target.Handle && observed?.Descriptor.Id == layoutId)
        {
            changed = true;
            return LayoutSelectionResult.Confirmed;
        }
        if (!accepted && current == previous && observed == original &&
            original.Descriptor.Support == LayoutSupport.Supported)
            return LayoutSelectionResult.Failed;
        return LayoutSelectionResult.Indeterminate;
    }

    private sealed record ResolvedLayout(nint Handle, LayoutDescriptor Descriptor);

    private IReadOnlyList<ResolvedLayout>? ReadLayouts()
    {
        var snapshots = platform.GetInstalledLayouts();
        if (snapshots is null || snapshots.Any(snapshot => snapshot.Handle is 0 or 1) ||
            snapshots.Select(snapshot => snapshot.Handle).Distinct().Count() != snapshots.Count)
            return null;

        var matches = snapshots.Select(snapshot => LayoutProjection.Match(snapshot)).ToArray();
        var result = new ResolvedLayout[snapshots.Count];
        for (int index = 0; index < snapshots.Count; index++)
        {
            var snapshot = snapshots[index];
            var match = matches[index];
            LayoutDescriptor descriptor;
            if (match is null)
            {
                string languageName = GetLanguageName(snapshot.LanguageId);
                descriptor = new(null, $"{languageName} (unsupported layout)", null, LayoutSupport.Unsupported);
            }
            else if (matches.Count(candidate => candidate == match) > 1)
            {
                descriptor = new(null, $"{match.Descriptor.DisplayName} (ambiguous layout)",
                    match.Descriptor.Language, LayoutSupport.Ambiguous);
            }
            else
            {
                descriptor = match.Descriptor;
            }
            result[index] = new(snapshot.Handle, descriptor);
        }
        return result;
    }

    private static string GetLanguageName(ushort languageId)
    {
        try
        {
            return CultureInfo.GetCultureInfo(languageId).EnglishName;
        }
        catch (CultureNotFoundException)
        {
            return "Unknown language";
        }
    }
}

internal sealed class NativeWindowsLayoutPlatform : IWindowsLayoutPlatform
{
    private const uint ScanCodeToVirtualKey = 1;
    private const uint DoNotChangeKeyboardState = 4;
    private const int VirtualKeyShift = 0x10;
    private const int VirtualKeyCapsLock = 0x14;

    public IReadOnlyList<KeyboardLayoutSnapshot>? GetInstalledLayouts()
    {
        // Флаг no-state-change функции ToUnicodeEx доступен начиная с Windows 10 1607.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393))
            return null;

        nint[]? handles = ReadHandles();
        if (handles is null)
            return null;

        var snapshots = new KeyboardLayoutSnapshot[handles.Length];
        for (int index = 0; index < handles.Length; index++)
        {
            nint handle = handles[index];
            ushort languageId = unchecked((ushort)handle);
            // ID языка сам по себе недостаточно. Необходимо проверить все четыре основных проекции
            // модификаторов;
            // современные версии Windows могут связать IME с обычной раскладкой клавиатуры.
            bool canProject = languageId is 0x0409 or 0x0809 or 0x0419;
            snapshots[index] = new(handle, languageId,
                canProject ? ReadProjection(handle, false, false) : null,
                canProject ? ReadProjection(handle, true, false) : null,
                canProject ? ReadProjection(handle, false, true) : null,
                canProject ? ReadProjection(handle, true, true) : null);
        }

        // Отклонять изменяющийся список вместо того, чтобы показывать частично разрешенные записи.
        var after = ReadHandles();
        return after is not null && handles.SequenceEqual(after) ? snapshots : null;
    }

    private static nint[]? ReadHandles()
    {
        int count = GetKeyboardLayoutList(0, null);
        if (count <= 0)
            return null;
        // Дополнительное место обнаруживает рост между вызовами count и copy.
        var handles = new nint[count + 1];
        return GetKeyboardLayoutList(handles.Length, handles) == count ? handles[..count] : null;
    }

    private static string? ReadProjection(nint handle, bool shifted, bool capsLock)
    {
        // Предоставляются только синтетическое состояние модификатора и фиксированные позиции. Никакое
        // реальное
        // состояние клавиатуры не читается, а мертвые клавиши/многобайтовые результаты отклоняются.
        var state = new byte[256];
        if (shifted)
            state[VirtualKeyShift] = 0x80;
        if (capsLock)
            state[VirtualKeyCapsLock] = 1;
        var buffer = new char[8];
        var reading = new char[LayoutProjection.ScanCodes.Length];
        for (int index = 0; index < reading.Length; index++)
        {
            uint scanCode = (uint)LayoutProjection.ScanCodes[index];
            uint virtualKey = MapVirtualKeyExW(scanCode, ScanCodeToVirtualKey, handle);
            if (virtualKey == 0 ||
                ToUnicodeEx(virtualKey, scanCode, state, buffer, buffer.Length, DoNotChangeKeyboardState, handle) != 1)
                return null;
            reading[index] = buffer[0];
        }
        return new string(reading);
    }

    public nint GetCurrentLayout() => GetKeyboardLayout(0);
    public bool TryActivateLayout(nint handle) =>
        handle is not (0 or 1) && ActivateKeyboardLayout(handle, 0) != 0;

    // HKL — это заимствованные идентификаторы локали, а не собственные дескрипторы ядра.
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetKeyboardLayoutList(int count, [Out] nint[]? handles);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint ActivateKeyboardLayout(nint handle, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint MapVirtualKeyExW(uint code, uint mapType, nint handle);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint virtualKey, uint scanCode, [In] byte[] state,
        [Out] char[] buffer, int bufferLength, uint flags, nint handle);

}
