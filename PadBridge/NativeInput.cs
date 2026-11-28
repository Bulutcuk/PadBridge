using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace PadBridge;

internal static class Win
{
    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetCursorPos(out POINT p);

    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")] static extern IntPtr CreateCursor(IntPtr hInst, int xHot, int yHot, int w, int h, byte[] andPlane, byte[] xorPlane);
    [DllImport("user32.dll")] static extern bool SetSystemCursor(IntPtr hcur, uint id);
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint param, IntPtr pv, uint winIni);

    private static readonly uint[] CursorIds = { 32512, 32513, 32514, 32515, 32516, 32642, 32643, 32644, 32645, 32646, 32648, 32649, 32650 };
    private static bool _cursorHidden;

    /// <summary>Hides (or restores) the system mouse cursor everywhere by swapping in a blank cursor.</summary>
    public static void SetCursorHidden(bool hide)
    {
        if (hide == _cursorHidden) return;
        _cursorHidden = hide;
        try
        {
            if (!hide) { SystemParametersInfo(0x0057 /*SPI_SETCURSORS*/, 0, IntPtr.Zero, 0); return; }
            var and = new byte[128]; var xor = new byte[128];
            Array.Fill(and, (byte)0xFF);
            foreach (var id in CursorIds) SetSystemCursor(CreateCursor(IntPtr.Zero, 0, 0, 32, 32, and, xor), id);
        }
        catch { }
    }

    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint ms);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    public static void DragMove(IntPtr handle)
    {
        ReleaseCapture();
        SendMessage(handle, 0xA1 /*WM_NCLBUTTONDOWN*/, (IntPtr)2 /*HTCAPTION*/, IntPtr.Zero);
    }
}

/// <summary>
/// Genel klavye/fare kancası. Handler true dönerse olay yutulur (oyuna/uygulamaya gitmez).
/// Kanca, kurulduğu (UI) iş parçacığında çağrılır; handler'lar hızlı olmalıdır.
/// </summary>
internal sealed class GlobalInput : IDisposable
{
    /// <summary>(tuş, basıldı mı) → olay yutulsun mu? Fare tuşları da Keys.LButton vb. olarak gelir.</summary>
    public Func<Keys, bool, bool>? KeyHandler;
    /// <summary>(x, y) → olay yutulsun mu?</summary>
    public Func<int, int, bool>? MoveHandler;

    private readonly LowLevelProc _mouseProc;
    private readonly LowLevelProc _keyboardProc;
    private IntPtr _mouseHook;
    private IntPtr _keyboardHook;

    public GlobalInput()
    {
        _mouseProc = MouseCallback;
        _keyboardProc = KeyboardCallback;
        IntPtr module = GetModuleHandle(null);

        _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
        if (_mouseHook == IntPtr.Zero)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());

        _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
        if (_keyboardHook == IntPtr.Zero)
        {
            int err = Marshal.GetLastWin32Error();
            UnhookWindowsHookEx(_mouseHook);
            _mouseHook = IntPtr.Zero;
            throw new System.ComponentModel.Win32Exception(err);
        }
    }

    private bool Btn(Keys key, bool down) => KeyHandler?.Invoke(key, down) ?? false;

    private IntPtr MouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                var d = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                bool swallow = false;
                switch ((int)wParam)
                {
                    case WM_MOUSEMOVE: swallow = MoveHandler?.Invoke(d.pt.X, d.pt.Y) ?? false; break;
                    case WM_LBUTTONDOWN: swallow = Btn(Keys.LButton, true); break;
                    case WM_LBUTTONUP: swallow = Btn(Keys.LButton, false); break;
                    case WM_RBUTTONDOWN: swallow = Btn(Keys.RButton, true); break;
                    case WM_RBUTTONUP: swallow = Btn(Keys.RButton, false); break;
                    case WM_MBUTTONDOWN: swallow = Btn(Keys.MButton, true); break;
                    case WM_MBUTTONUP: swallow = Btn(Keys.MButton, false); break;
                    case WM_XBUTTONDOWN: swallow = Btn(XButton(d.mouseData), true); break;
                    case WM_XBUTTONUP: swallow = Btn(XButton(d.mouseData), false); break;
                }
                if (swallow) return (IntPtr)1;
            }
            catch { /* kanca içinde istisna sistemi dondurmasın */ }
        }
        return CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    private static Keys XButton(uint mouseData) => (mouseData >> 16) == 2 ? Keys.XButton2 : Keys.XButton1;

    private IntPtr KeyboardCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            try
            {
                int msg = (int)wParam;
                bool down = msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN;
                bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                if (down || up)
                {
                    var d = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    var key = Names.Normalize((Keys)d.vkCode);
                    if (KeyHandler?.Invoke(key, down) ?? false) return (IntPtr)1;
                }
            }
            catch { }
        }
        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
        _mouseHook = IntPtr.Zero;
        _keyboardHook = IntPtr.Zero;
    }

    private const int WH_MOUSE_LL = 14;
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_MOUSEMOVE = 0x0200;
    private const int WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205;
    private const int WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208;
    private const int WM_XBUTTONDOWN = 0x020B, WM_XBUTTONUP = 0x020C;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101;
    private const int WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;

    private delegate IntPtr LowLevelProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public Win.POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint vkCode, scanCode, flags, time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, Delegate lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
