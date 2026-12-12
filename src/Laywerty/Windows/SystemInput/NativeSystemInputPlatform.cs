using System.Runtime.InteropServices;
using System.Text;
using Laywerty.Core.Settings;
using Laywerty.Windows.Layouts;

namespace Laywerty.Windows.SystemInput;

/// <summary>
/// Нативная реализация <see cref="ISystemInputPlatform"/> для Windows.
/// Она читает контекст переднего плана через user32/kernel32/advapi32 и применяет
/// синтезированную коррекцию с помощью <c>SendInput</c> (события символов Unicode)
/// и необязательной смены языка ввода. Каждый вызов Win32 защищён проверкой ОС,
/// и при неудачном чтении возвращается null-контекст или <c>false</c> вместо частичного результата.
/// Дескрипторы процесса/раскладки заимствуются и никогда не сохраняются или закрываются.
/// </summary>
public sealed class NativeSystemInputPlatform : ISystemInputPlatform
{
    // Метка записывается в dwExtraInfo при собственных подстановках SendInput, чтобы низкоуровневый перехват
    // не отслеживал их повторно. Общая с SystemInputHook.
    internal const uint OwnInputMarker = 0x4D4B5953;

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const uint TokenElevation = 20;
    private const uint InputKeyboard = 1;
    private const uint KeyEventFKeyUp = 0x0002;
    private const uint KeyEventFUnicode = 0x0004;
    private const int VirtualKeyBack = 0x08;
    private const int GwlStyle = -16;
    private const int EditPassword = 0x0020;
    private const int EditReadOnly = 0x0800;
    private const uint InputLanguageChangeRequest = 0x0050;
    private const uint EditGetSelection = 0x00B0;
    private const uint EditReplaceSelection = 0x00C2;
    private const uint GetTextLength = 0x000E;
    private const uint AbortIfHung = 0x0002;

    private static readonly nuint OwnInput = unchecked((nuint)OwnInputMarker);

    /// <inheritdoc />
    public ForegroundContext? GetForegroundContext()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        nint window = GetForegroundWindow();
        if (window == 0)
            return null;

        uint processId;
        uint threadId = GetWindowThreadProcessId(window, out processId);
        if (threadId == 0)
            return null;

        string? executableName = null;
        bool elevationKnown = false;
        bool elevated = false;

        nint process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process != 0)
        {
            try
            {
                executableName = ReadImageName(process);
                elevationKnown = TryReadElevation(process, out elevated);
            }
            finally
            {
                CloseHandle(process);
            }
        }

        // Если сведения о процессе недоступны, считаем его процессом с повышенными привилегиями, чтобы
        // координатор отклонил действие в непроверенной цели.
        if (!elevationKnown)
            elevated = true;

        nint focusWindow = FocusOf(threadId, window);
        bool isPassword = IsPasswordField(focusWindow);
        nint layoutHandle = GetKeyboardLayout(threadId);

        return new ForegroundContext(window, processId, executableName, focusWindow,
            layoutHandle, isPassword, elevated, processId == (uint)Environment.ProcessId);
    }

    public bool IsAtInputStart(ForegroundContext context, int typedLength, bool allowBeforeLastCharacter = false)
    {
        if (!OperatingSystem.IsWindows() || typedLength is <= 0 or > 0xFFFF ||
            context.IsPasswordField || context.IsElevated || context.IsSameProcess)
            return false;

        // Для стандартного поля Edit запрашиваем только длину и позицию выделения, без содержимого.
        var className = new StringBuilder(256);
        if (GetClassNameW(context.FocusWindow, className, className.Capacity) == 0 ||
            GetForegroundContext() != context)
            return false;

        if (className.ToString() != "Edit")
            return AccessibilityInputStart.IsAtStart(context.ProcessId, typedLength, allowBeforeLastCharacter) &&
                GetForegroundContext() == context;

        if (SendMessageTimeoutW(context.FocusWindow, GetTextLength, 0, 0, AbortIfHung, 20, out nuint length) == 0 ||
            (length != (nuint)typedLength && !(allowBeforeLastCharacter && length == (nuint)(typedLength - 1))) ||
            SendMessageTimeoutW(context.FocusWindow, EditGetSelection, 0, 0, AbortIfHung, 20, out nuint selection) == 0)
            return false;

        return selection == (length << 16 | length) &&
            GetForegroundContext() == context;
    }

    public bool CanLearn(ForegroundContext context)
    {
        if (!OperatingSystem.IsWindows() || context.IsPasswordField || context.IsElevated ||
            context.IsSameProcess || context.ExecutableName is null || GetForegroundContext() != context)
            return false;

        var className = new StringBuilder(256);
        if (GetClassNameW(context.FocusWindow, className, className.Capacity) == 0)
            return false;

        bool allowed;
        if (className.ToString() == "Edit")
        {
            int style = ReadWindowStyle(context.FocusWindow);
            allowed = style != 0 && (style & (EditPassword | EditReadOnly)) == 0;
        }
        else
            allowed = AccessibilityInputStart.IsNonPasswordEdit(context.ProcessId);
        return allowed && GetForegroundContext() == context;
    }

    SelectionConversionResult ISystemInputPlatform.ConvertSelection(ForegroundContext context,
        string targetLayoutId, Func<string, string?> convert)
    {
        if (!OperatingSystem.IsWindows() || context.IsPasswordField || context.IsElevated ||
            context.IsSameProcess || context.ExecutableName is null || GetForegroundContext() != context)
            return SelectionConversionResult.NotConverted;

        bool nativeEdit = IsStandardEdit(context.FocusWindow);
        (uint Start, uint End)? nativeSelection = null;
        if (nativeEdit)
        {
            int style = ReadWindowStyle(context.FocusWindow);
            if (style == 0 || (style & (EditPassword | EditReadOnly)) != 0)
                return SelectionConversionResult.NotConverted;
            nativeSelection = ReadEditSelection(context.FocusWindow);
            if (nativeSelection is not { } range)
                return SelectionConversionResult.NotConverted;
            if (range.Start == range.End)
                return SelectionConversionResult.NoSelection;
        }

        var result = AccessibilitySelection.Convert(context.ProcessId, convert, replacement =>
        {
            var inputs = nativeEdit ? null :
                BuildInputs(new SystemInputPlan(0, replacement, TrailingSpace: false, SwitchLayout: false));
            if (!IsWindowUnicode(context.FocusWindow) ||
                GetForegroundContext() != context || SystemInputHook.HasHeldModifiers())
                return false;
            bool replaced = inputs is not null
                ? SendInputs(inputs)
                : ReadEditSelection(context.FocusWindow) == nativeSelection &&
                    ReplaceEditSelection(context.FocusWindow, EditReplaceSelection, 1, replacement,
                        AbortIfHung, 20, out _) != 0;
            if (!replaced)
                return false;
            if (TryResolveLayoutHandle(targetLayoutId, out nint layout) && GetForegroundContext() == context)
                PostMessageW(context.FocusWindow, InputLanguageChangeRequest, 0, layout);
            return true;
        });
        return nativeEdit && result is SelectionConversionResult.Unavailable or SelectionConversionResult.NoSelection
            ? SelectionConversionResult.NotConverted
            : result;
    }

    /// <inheritdoc />
    public bool TryApplyInput(SystemInputPlan plan, string? targetLayoutId)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        // Переключатель — по возможности: если не удаётся разрешить целевую раскладку
        // (функция TryResolveLayoutHandle завершается ошибкой) или сообщение WM_INPUTLANGCHANGEREQUEST
        // отбрасывается целевой окном, текст всё равно инъецируется, но раскладка не меняется —
        // "частичная коррекция". Это допустимо для фонового пути коррекции.
        if (plan.SwitchLayout && targetLayoutId is not null &&
            TryResolveLayoutHandle(targetLayoutId, out nint layout))
        {
            // По возможности отправляем запрос смены раскладки активного окна; последующая подстановка
            // Unicode не зависит от раскладки.
            nint focus = ReadFocusWindow();
            if (focus != 0)
                PostMessageW(focus, InputLanguageChangeRequest, 0, layout);
        }

        return SendInputs(BuildInputs(plan));
    }

    private static INPUT[] BuildInputs(SystemInputPlan plan)
    {
        int backspaces = plan.BackspaceCount;
        int characters = plan.Replacement.Length;
        int spaces = plan.TrailingSpace ? 1 : 0;
        int count = (backspaces + characters + spaces) * 2;
        var inputs = new INPUT[count];
        int written = 0;
        for (int i = 0; i < backspaces; i++)
        {
            inputs[written++] = KeyDown(VirtualKeyBack);
            inputs[written++] = KeyUp(VirtualKeyBack);
        }
        foreach (char c in plan.Replacement)
        {
            inputs[written++] = CharDown(c);
            inputs[written++] = CharUp(c);
        }
        if (spaces != 0)
        {
            inputs[written++] = CharDown(' ');
            inputs[written++] = CharUp(' ');
        }

        return inputs;
    }

    private static bool SendInputs(INPUT[] inputs)
    {
        // Частичная или неудачная отправка не повторяется; вызывающая сторона отказывается от слова.
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) == (uint)inputs.Length;
    }

    /// <inheritdoc />
    public bool TrySwitchLayout(string targetLayoutId)
    {
        if (!OperatingSystem.IsWindows() ||
            !TryResolveLayoutHandle(targetLayoutId, out nint layout))
            return false;
        nint focus = ReadFocusWindow();
        if (focus == 0)
            return false;
        return PostMessageW(focus, InputLanguageChangeRequest, 0, layout);
    }

    /// <summary>Идентификатор приложения процесса или null, если сведения о процессе недоступны.</summary>
    internal static string? ExecutableNameOf(uint processId)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        nint process = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (process == 0)
            return null;
        try { return ReadImageName(process); }
        finally { CloseHandle(process); }
    }

    private static string? ReadImageName(nint process)
    {
        var buffer = new StringBuilder(1024);
        uint size = (uint)buffer.Capacity;
        if (!QueryFullProcessImageNameW(process, 0, buffer, ref size))
            return null;
        return AppIdentity.Normalize(buffer.ToString(0, (int)size));
    }

    private static bool TryReadElevation(nint process, out bool elevated)
    {
        elevated = false;
        if (!OpenProcessToken(process, TokenQuery, out nint token))
            return false;
        try
        {
            var elevation = default(TOKEN_ELEVATION);
            if (!GetTokenInformation(token, TokenElevation, out elevation,
                    (uint)Marshal.SizeOf<TOKEN_ELEVATION>(), out _))
                return false;
            elevated = elevation.TokenIsElevated != 0;
            return true;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    private static bool IsPasswordField(nint focusWindow) =>
        IsStandardEdit(focusWindow) && (ReadWindowStyle(focusWindow) & EditPassword) != 0;

    private static bool IsStandardEdit(nint window)
    {
        var className = new StringBuilder(256);
        return RealGetWindowClassW(window, className, (uint)className.Capacity) != 0 && className.ToString() == "Edit";
    }

    private static (uint Start, uint End)? ReadEditSelection(nint window) =>
        ReadEditSelection(window, EditGetSelection, out uint start, out uint end, AbortIfHung, 20, out _) != 0
            ? (start, end)
            : null;

    private static nint ReadFocusWindow()
    {
        nint window = GetForegroundWindow();
        if (window == 0)
            return 0;
        uint threadId = GetWindowThreadProcessId(window, out _);
        return FocusOf(threadId, window);
    }

    private static nint FocusOf(uint threadId, nint fallback)
    {
        var info = new GUITHREADINFO { cbSize = Marshal.SizeOf<GUITHREADINFO>() };
        if (!GetGUIThreadInfo(idThread: threadId, ref info))
            return fallback;
        return info.hwndFocus != 0 ? info.hwndFocus : fallback;
    }

    private static bool TryResolveLayoutHandle(string targetLayoutId, out nint handle)
    {
        handle = 0;
        ushort languageId = targetLayoutId switch
        {
            LayoutProjection.UsId => 0x0409,
            LayoutProjection.UkId => 0x0809,
            LayoutProjection.RussianId => 0x0419,
            _ => 0
        };
        if (languageId == 0)
            return false;

        int count = GetKeyboardLayoutList(0, null);
        if (count <= 0)
            return false;
        var handles = new nint[count];
        if (GetKeyboardLayoutList(count, handles) != count)
            return false;
        foreach (nint installed in handles)
        {
            if (unchecked((ushort)installed) == languageId)
            {
                handle = installed;
                return true;
            }
        }
        return false;
    }

    // INPUT занимает 40 байт в 64-битном процессе и 28 байт в 32-битном.
    private static INPUT KeyDown(ushort virtualKey) => new()
    {
        type = InputKeyboard,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = virtualKey, dwExtraInfo = OwnInput } }
    };

    private static INPUT KeyUp(ushort virtualKey) => new()
    {
        type = InputKeyboard,
        U = new InputUnion { ki = new KEYBDINPUT { wVk = virtualKey, dwFlags = KeyEventFKeyUp, dwExtraInfo = OwnInput } }
    };

    private static INPUT CharDown(char c) => new()
    {
        type = InputKeyboard,
        U = new InputUnion { ki = new KEYBDINPUT { wScan = (ushort)c, dwFlags = KeyEventFUnicode, dwExtraInfo = OwnInput } }
    };

    private static INPUT CharUp(char c) => new()
    {
        type = InputKeyboard,
        U = new InputUnion { ki = new KEYBDINPUT { wScan = (ushort)c, dwFlags = KeyEventFUnicode | KeyEventFKeyUp, dwExtraInfo = OwnInput } }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GUITHREADINFO
    {
        public int cbSize;
        public int flags;
        public nint hwndActive;
        public nint hwndFocus;
        public nint hwndCapture;
        public nint hwndMenuOwner;
        public nint hwndMoveSize;
        public nint hwndCaret;
        public RECT rcCaret;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int left;
        public int top;
        public int right;
        public int bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_ELEVATION
    {
        public uint TokenIsElevated;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(nint hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint idThread, ref GUITHREADINFO pgui);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(nint hWnd, uint msg, nuint wParam, nint lParam,
        uint flags, uint timeout, out nuint result);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint RealGetWindowClassW(nint hWnd, StringBuilder className, uint capacity);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowUnicode(nint hWnd);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
    private static extern nint ReadEditSelection(nint hWnd, uint msg, out uint start, out uint end,
        uint flags, uint timeout, out nuint result);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint ReplaceEditSelection(nint hWnd, uint msg, nuint undoable, string replacement,
        uint flags, uint timeout, out nuint result);

    internal static int ReadWindowStyle(nint window) => GetWindowLongW(window, GwlStyle);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetWindowLongW(nint hWnd, int nIndex);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetKeyboardLayout(uint threadId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint ProcessHandle, uint DesiredAccess, out nint TokenHandle);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(nint TokenHandle, uint TokenInformationClass,
        out TOKEN_ELEVATION TokenInformation, uint TokenInformationLength, out uint ReturnLength);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint SendInput(uint cInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetKeyboardLayoutList(int count, [Out] nint[]? handles);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint Msg, nint wParam, nint lParam);
}
