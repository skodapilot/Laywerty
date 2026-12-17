using System.Runtime.InteropServices;

namespace Laywerty.Windows.SystemInput;

/// <summary>
/// Устанавливает глобальные низкоуровневые перехваты клавиатуры и мыши (WH_KEYBOARD_LL и WH_MOUSE_LL) в
/// выделенном фоновом потоке с циклом GetMessage, преобразует символ каждого нажатия по раскладке активного
/// окна и вызывает <see cref="EventRaised"/> с <see cref="SystemInputEvent"/>. Обратный вызов наблюдает за
/// вводом, не подавляя его, не выделяет память на горячем пути, помечает собственные и внешние подставленные
/// события (общей меткой <c>dwExtraInfo</c> и флагом <c>LLKHF_INJECTED</c>), чтобы классификатор отклонял их,
/// и удерживает ссылки на делегаты <c>HOOKPROC</c> в полях экземпляра, чтобы GC не собрал их при активном
/// перехвате. Класс относится к нативной интеграции; автоматические тесты используют синтетический ввод и не
/// устанавливают перехваты.
/// </summary>
public sealed class SystemInputHook : IDisposable
{
    private const int HookKeyboardLowLevel = 13;
    private const int HookMouseLowLevel = 14;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const int WmQuit = 0x0012;

    private const int VirtualKeyShift = 0x10;
    private const int VirtualKeyControl = 0x11;
    private const int VirtualKeyMenu = 0x12;
    private const int VirtualKeyCapital = 0x14;
    private const int VirtualKeyBack = 0x08;
    private const int VirtualKeySpace = 0x20;
    private const int VirtualKeyReturn = 0x0D;
    private const int VirtualKeyTab = 0x09;
    private const int VirtualKeyLeftShift = 0xA0;
    private const int VirtualKeyRightShift = 0xA1;
    private const int VirtualKeyLeftControl = 0xA2;
    private const int VirtualKeyRightControl = 0xA3;
    private const int VirtualKeyLeftAlt = 0xA4;
    private const int VirtualKeyRightAlt = 0xA5;
    private const int VirtualKeyLeftWindows = 0x5B;
    private const int VirtualKeyRightWindows = 0x5C;

    // LLKHF_INJECTED — установлен при клавиатурном вводе, симулированном другим процессом
    // (SendInput/keybd_event из инструмента макросов, экранного читателя, KVM или второго хоста);
    // неясно для ToUnicodeEx, но авторитетно для обнаружения подделки.
    private const uint LlkhfInjected = 0x10;

    private delegate nint LowLevelProc(int nCode, nint wParam, nint lParam);

    // Сохранено в полях на всё время жизни хука: сборщик мусора мог бы оставить устаревший нативный хук,
    // который вызовет сбой или будет работать бездействующим.
    private readonly LowLevelProc keyboardProc;
    private readonly LowLevelProc mouseProc;

    // Состояние без выделения памяти на горячем пути, принадлежащее исключительно потоку цикла сообщений.
    private readonly byte[] keyState = new byte[256];
    private readonly char[] translateBuffer = new char[4];

    private readonly ManualResetEventSlim installedEvent = new(false);

    private Thread? thread;
    private uint threadId;
    private nint keyboardHook;
    private nint mouseHook;
    private bool started;
    private bool installFailed;
    private ModifierState modifiers;
    private bool capsToggled;

    public SystemInputHook(NativeSystemInputPlatform platform)
    {
        _ = platform ?? throw new ArgumentNullException(nameof(platform));
        keyboardProc = KeyboardProc;
        mouseProc = MouseProc;
    }

    /// <summary>Переведенное наблюдение за клавиатурой; вызывается в потоке хука.</summary>
    public event Action<SystemInputEvent>? EventRaised;

    /// <summary>Запускает поток хуков. Идемпотентно; возвращает false, если невозможно установить
    /// хуки.</summary>
    public bool TryStart()
    {
        if (started)
            return true;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0))
            return false;

        installedEvent.Reset();
        installFailed = false;
        started = true;
        thread = new Thread(MessageLoop) { IsBackground = true, Name = "Laywerty system input hook" };
        thread.Start();
        if (!installedEvent.Wait(TimeSpan.FromSeconds(5)) || installFailed)
        {
            started = false;
            ShutdownThread();
            return false;
        }
        return true;
    }

    /// <summary>Снимает хуки и завершает поток хуков. Идемпотентно.</summary>
    public void Stop()
    {
        if (!started)
            return;
        started = false;
        ShutdownThread();
    }

    /// <summary>Отправляет WM_QUIT в поток цикла и ожидает его завершения, освобождая все установленные
    /// хуки.</summary>
    private void ShutdownThread()
    {
        uint id = threadId;
        if (id != 0)
            PostThreadMessageW(id, WmQuit, 0, 0);
        Thread? worker = thread;
        thread = null;
        if (worker is not null && worker != Thread.CurrentThread)
            worker.Join(TimeSpan.FromSeconds(2));
        threadId = 0;
    }

    public void Dispose() => Stop();

    private void MessageLoop()
    {
        try
        {
            threadId = GetCurrentThreadId();
            nint keyboard = SetWindowsHookExW(HookKeyboardLowLevel, keyboardProc, GetModuleHandleW(null), 0);
            nint mouse = SetWindowsHookExW(HookMouseLowLevel, mouseProc, GetModuleHandleW(null), 0);
            keyboardHook = keyboard;
            mouseHook = mouse;
            if (keyboard == 0 || mouse == 0)
            {
                installFailed = true;
                installedEvent.Set();
                return;
            }
            SeedKeyState();
            installedEvent.Set();

            while (GetMessageW(out MSG message, 0, 0, 0) > 0)
            {
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }
        }
        finally
        {
            UnhookWindowsHookEx(keyboardHook);
            UnhookWindowsHookEx(mouseHook);
            keyboardHook = 0;
            mouseHook = 0;
        }
    }

    private nint KeyboardProc(int nCode, nint wParam, nint lParam)
    {
        try
        {
            if (nCode == 0 && lParam != 0)
            {
                bool down = wParam == WmKeyDown || wParam == WmSysKeyDown;
                bool up = wParam == WmKeyUp || wParam == WmSysKeyUp;
                if (down || up)
                {
                    var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    int virtualKey = unchecked((int)data.vkCode);
                    bool ownCorrection = data.dwExtraInfo == (nuint)NativeSystemInputPlatform.OwnInputMarker;
                    bool injected = ownCorrection || (data.flags & LlkhfInjected) != 0;
                    UpdateKey(virtualKey, down, data.scanCode, injected, ownCorrection, TimeProvider.System.GetTimestamp());
                }
            }
        }
        catch
        {
            // Обратный вызов хука никогда не должен выбрасывать исключение; всегда передавать входной сигнал.
        }
        return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
    }

    private nint MouseProc(int nCode, nint wParam, nint lParam)
    {
        // Нажатие мыши может изменить позицию курсора в том же поле. Для отмены ожидающей
        // обратной связи достаточно самого события; координаты и содержимое поля не нужны.
        try
        {
            if (nCode == 0 && wParam is 0x0201 or 0x0204 or 0x0207 or 0x020B)
                EventRaised?.Invoke(new SystemInputEvent { IsDown = true, IsPointerAction = true });
        }
        catch
        {
            // Как и клавиатурный хук, всегда передаём исходное событие дальше.
        }
        return CallNextHookEx(mouseHook, nCode, wParam, lParam);
    }

    private void UpdateKey(int virtualKey, bool down, uint scanCode, bool injected, bool ownCorrection, long timestamp)
    {
        bool shiftKey = virtualKey is VirtualKeyLeftShift or VirtualKeyRightShift;
        var shiftTarget = shiftKey && !injected ? NativeSystemInputPlatform.ObserveForegroundFocus() :
            ((nint Window, nint FocusWindow)?)null;

        if (!modifiers.Update(virtualKey, down, keyState))
        {
            if (virtualKey == VirtualKeyCapital)
            {
                if (down)
                {
                    capsToggled = !capsToggled;
                    SetCapsLockState();
                }
            }
            else
                SetKeyState(virtualKey, down);
        }

        if (!down)
        {
            if (shiftKey)
            {
                EventRaised?.Invoke(new SystemInputEvent(
                    VirtualKey: virtualKey,
                    IsDown: false,
                    IsInjected: injected,
                    Control: modifiers.Control,
                    Alt: modifiers.Alt,
                    Win: modifiers.Win,
                    Shift: modifiers.Shift,
                    CapsLock: capsToggled,
                    Backspace: false,
                    Space: false,
                    Enter: false,
                    Tab: false,
                    Text: null)
                {
                    IsOwnCorrection = ownCorrection,
                    HookTimestamp = timestamp,
                    HookShiftTarget = shiftTarget
                });
            }
            return;
        }

        char? text = Translate(virtualKey, scanCode);
        var observation = new SystemInputEvent(
            VirtualKey: virtualKey,
            IsDown: true,
            IsInjected: injected,
            Control: modifiers.Control,
            Alt: modifiers.Alt,
            Win: modifiers.Win,
            Shift: modifiers.Shift,
            CapsLock: capsToggled,
            Backspace: virtualKey == VirtualKeyBack,
            Space: virtualKey == VirtualKeySpace,
            Enter: virtualKey == VirtualKeyReturn,
            Tab: virtualKey == VirtualKeyTab,
            Text: text)
        {
            IsOwnCorrection = ownCorrection,
            HookTimestamp = timestamp,
            HookShiftTarget = shiftTarget
        };
        EventRaised?.Invoke(observation);
    }

    private char? Translate(int virtualKey, uint scanCode)
    {
        nint foreground = GetForegroundWindow();
        if (foreground == 0)
            return null;
        uint foregroundThread = GetWindowThreadProcessId(foreground, out _);
        nint layout = GetKeyboardLayout(foregroundThread);
        if (layout == 0)
            return null;

        int result = ToUnicodeEx((uint)virtualKey, scanCode, keyState, translateBuffer,
            translateBuffer.Length, 0, layout);
        return result == 1 ? translateBuffer[0] : null;
    }

    private void SetKeyState(int virtualKey, bool down)
    {
        if ((uint)virtualKey >= 256)
            return;
        keyState[virtualKey] = down ? (byte)0x80 : (byte)0x00;
    }

    private void SetCapsLockState() =>
        keyState[VirtualKeyCapital] = (byte)((keyState[VirtualKeyCapital] & 0x80) | (capsToggled ? 0x01 : 0x00));

    /// <summary>
    /// Инициализирует снимок модификаторов и зеркало ToUnicodeEx при подключении,
    /// чтобы модификаторы, уже удерживаемые (или Caps Lock уже включен) до активации хука,
    /// не были неправильно переведены. GetAsyncKeyState сообщает о физическом состоянии;
    /// бит переключения Caps Lock читается из GetKeyState, потому что GetAsyncKeyState
    /// сообщает только временное состояние нажатия.
    /// </summary>
    private void SeedKeyState()
    {
        modifiers = default;
        for (int key = VirtualKeyLeftShift; key <= VirtualKeyRightAlt; key++)
            modifiers.Update(key, IsDown(key), keyState);
        modifiers.Update(VirtualKeyLeftWindows, IsDown(VirtualKeyLeftWindows), keyState);
        modifiers.Update(VirtualKeyRightWindows, IsDown(VirtualKeyRightWindows), keyState);
        capsToggled = (GetKeyState(VirtualKeyCapital) & 0x01) != 0;
        SetCapsLockState();
    }

    // Состояния сторон независимы: отпускание одной клавиши не снимает ещё удерживаемый модификатор.
    internal struct ModifierState
    {
        private int downKeys;
        internal readonly bool Shift => (downKeys & 0x007) != 0;
        internal readonly bool Control => (downKeys & 0x038) != 0;
        internal readonly bool Alt => (downKeys & 0x1C0) != 0;
        internal readonly bool Win => (downKeys & 0x600) != 0;

        internal bool Update(int key, bool pressed, Span<byte> keyboardState)
        {
            int bit = key switch
            {
                VirtualKeyShift => 0,
                VirtualKeyLeftShift => 1,
                VirtualKeyRightShift => 2,
                VirtualKeyControl => 3,
                VirtualKeyLeftControl => 4,
                VirtualKeyRightControl => 5,
                VirtualKeyMenu => 6,
                VirtualKeyLeftAlt => 7,
                VirtualKeyRightAlt => 8,
                VirtualKeyLeftWindows => 9,
                VirtualKeyRightWindows => 10,
                _ => -1
            };
            if (bit < 0)
                return false;

            int mask = 1 << bit;
            downKeys = pressed ? downKeys | mask : downKeys & ~mask;
            keyboardState[key] = pressed ? (byte)0x80 : (byte)0;
            keyboardState[VirtualKeyShift] = Shift ? (byte)0x80 : (byte)0;
            keyboardState[VirtualKeyControl] = Control ? (byte)0x80 : (byte)0;
            keyboardState[VirtualKeyMenu] = Alt ? (byte)0x80 : (byte)0;
            return true;
        }
    }

    internal static bool HasHeldModifiers() => IsDown(VirtualKeyShift) || IsDown(VirtualKeyControl) ||
        IsDown(VirtualKeyMenu) || IsDown(VirtualKeyLeftWindows) || IsDown(VirtualKeyRightWindows);

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public nuint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int x;
        public int y;
    }

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint SetWindowsHookExW(int idHook, LowLevelProc lpfn, nint hMod, uint dwThreadId);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hhk);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandleW(string? lpModuleName);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage([In] ref MSG lpMsg);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint DispatchMessageW([In] ref MSG lpMsg);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostThreadMessageW(uint idThread, uint Msg, nint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetKeyboardLayout(uint threadId);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint virtualKey, uint scanCode, [In] byte[] state,
        [Out] char[] buffer, int bufferLength, uint flags, nint handle);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetKeyState(int nVirtKey);
}
