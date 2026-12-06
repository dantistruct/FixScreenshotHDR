using System.Runtime.InteropServices;

namespace FixScreenshotHDR.Hotkeys;

public sealed class GlobalShortcutHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104;
    private const int WM_SYSKEYUP = 0x0105;
    private const int WM_HOTKEY = 0x0312;
    private const int WM_APP_TRIGGER_SNIP = 0x8000 + 0x42;

    private const uint LLKHF_INJECTED = 0x00000010;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    private const int VK_SHIFT = 0x10;
    private const int VK_CONTROL = 0x11;
    private const int VK_MENU = 0x12;
    private const int VK_SNAPSHOT = 0x2C;
    private const int VK_S = 0x53;
    private const int VK_LWIN = 0x5B;
    private const int VK_RWIN = 0x5C;
    private const ushort VK_UNASSIGNED_MASK_WIN = 0xE8;

    private const int HotkeyIdPrintScreen = 0x5001;
    private const int HotkeyIdCtrlShiftS = 0x5002;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_NOREPEAT = 0x4000;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct INPUT_UNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public INPUT_UNION u;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private sealed class HookMessageWindow : NativeWindow
    {
        private readonly Action _onTriggered;

        public HookMessageWindow(Action onTriggered)
        {
            _onTriggered = onTriggered;
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_APP_TRIGGER_SNIP || m.Msg == WM_HOTKEY)
            {
                _onTriggered();
                return;
            }

            base.WndProc(ref m);
        }
    }

    private readonly HookMessageWindow _messageWindow;
    private readonly LowLevelKeyboardProc _hookDelegate;
    private IntPtr _hookHandle;
    private volatile bool _enabled = true;
    private volatile bool _overrideWinShiftS = true;
    private volatile bool _overridePrintScreen = true;
    private volatile bool _enableBackupCtrlShiftS = true;
    private bool _suppressNextSKeyUp;
    private bool _suppressNextPrtScKeyUp;
    private bool _disposed;

    public GlobalShortcutHook(Action onSnipTriggered, bool startEnabled = true)
    {
        _messageWindow = new HookMessageWindow(onSnipTriggered);
        // Keep delegate rooted in instance field to prevent GC collection while hook is active.
        _hookDelegate = HookCallback;
        _enabled = startEnabled;

        if (startEnabled)
        {
            InstallLowLevelHook();
        }
    }

    public bool IsEnabled => _enabled;
    public bool IsHookInstalled => _hookHandle != IntPtr.Zero;

    public void SetEnabled(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        _enabled = enabled;
        if (enabled)
        {
            InstallLowLevelHook();
        }
        else
        {
            UninstallLowLevelHook();
            _suppressNextSKeyUp = false;
            _suppressNextPrtScKeyUp = false;
        }

        RefreshHotKeyRegistrations();
    }

    public void ApplySettings(bool overrideWinShiftS, bool overridePrintScreen, bool enableBackupCtrlShiftS)
    {
        _overrideWinShiftS = overrideWinShiftS;
        _overridePrintScreen = overridePrintScreen;
        _enableBackupCtrlShiftS = enableBackupCtrlShiftS;

        RefreshHotKeyRegistrations();
    }

    private void InstallLowLevelHook()
    {
        if (_hookHandle == IntPtr.Zero && !_disposed)
        {
            IntPtr moduleHandle = GetModuleHandle(null);
            _hookHandle = SetWindowsHookEx(WH_KEYBOARD_LL, _hookDelegate, moduleHandle, 0);
        }
    }

    private void UninstallLowLevelHook()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
    }

    private void RefreshHotKeyRegistrations()
    {
        if (_disposed)
        {
            return;
        }

        UnregisterHotKey(_messageWindow.Handle, HotkeyIdPrintScreen);
        UnregisterHotKey(_messageWindow.Handle, HotkeyIdCtrlShiftS);

        if (!_enabled)
        {
            return;
        }

        if (_overridePrintScreen)
        {
            RegisterHotKey(_messageWindow.Handle, HotkeyIdPrintScreen, MOD_NOREPEAT, VK_SNAPSHOT);
        }

        if (_enableBackupCtrlShiftS)
        {
            RegisterHotKey(_messageWindow.Handle, HotkeyIdCtrlShiftS, MOD_CONTROL | MOD_SHIFT | MOD_NOREPEAT, VK_S);
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);

            // Never intercept synthetic keystrokes (such as our Win-masking keystroke).
            if ((info.flags & LLKHF_INJECTED) == 0)
            {
                if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
                {
                    if (_overrideWinShiftS &&
                        info.vkCode == VK_S &&
                        (IsKeyDown(VK_LWIN) || IsKeyDown(VK_RWIN)) &&
                        IsKeyDown(VK_SHIFT) &&
                        !IsKeyDown(VK_CONTROL) &&
                        !IsKeyDown(VK_MENU))
                    {
                        SuppressWinReleaseStartMenu();
                        _suppressNextSKeyUp = true;
                        PostMessage(_messageWindow.Handle, WM_APP_TRIGGER_SNIP, IntPtr.Zero, IntPtr.Zero);
                        return (IntPtr)1;
                    }

                    if (_overridePrintScreen &&
                        info.vkCode == VK_SNAPSHOT &&
                        !IsKeyDown(VK_MENU) &&
                        !IsKeyDown(VK_CONTROL) &&
                        !IsKeyDown(VK_LWIN) &&
                        !IsKeyDown(VK_RWIN))
                    {
                        _suppressNextPrtScKeyUp = true;
                        PostMessage(_messageWindow.Handle, WM_APP_TRIGGER_SNIP, IntPtr.Zero, IntPtr.Zero);
                        return (IntPtr)1;
                    }
                }
                else if (msg == WM_KEYUP || msg == WM_SYSKEYUP)
                {
                    if (_suppressNextSKeyUp && info.vkCode == VK_S)
                    {
                        _suppressNextSKeyUp = false;
                        return (IntPtr)1;
                    }

                    if (_suppressNextPrtScKeyUp && info.vkCode == VK_SNAPSHOT)
                    {
                        _suppressNextPrtScKeyUp = false;
                        return (IntPtr)1;
                    }
                }
            }
        }

        return CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static bool IsKeyDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    /// <summary>
    /// Injects an unassigned key tap while Win is held so Explorer suppresses the Start Menu popup on Win release.
    /// </summary>
    private static void SuppressWinReleaseStartMenu()
    {
        var inputs = new INPUT[2];
        inputs[0] = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUT_UNION
            {
                ki = new KEYBDINPUT { wVk = VK_UNASSIGNED_MASK_WIN, dwFlags = 0 }
            }
        };
        inputs[1] = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUT_UNION
            {
                ki = new KEYBDINPUT { wVk = VK_UNASSIGNED_MASK_WIN, dwFlags = KEYEVENTF_KEYUP }
            }
        };

        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        UnregisterHotKey(_messageWindow.Handle, HotkeyIdPrintScreen);
        UnregisterHotKey(_messageWindow.Handle, HotkeyIdCtrlShiftS);
        _messageWindow.DestroyHandle();
        UninstallLowLevelHook();
    }
}
