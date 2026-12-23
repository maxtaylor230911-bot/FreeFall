using System.Runtime.InteropServices;
using System.Text;

namespace FreeFall;

[StructLayout(LayoutKind.Sequential)]
public struct RECT
{
    public int Left, Top, Right, Bottom;
    public RECT(int l, int t, int r, int b) { Left = l; Top = t; Right = r; Bottom = b; }
    public readonly int Width => Right - Left;
    public readonly int Height => Bottom - Top;
    public readonly bool IsEmpty => Width <= 0 || Height <= 0;
    public readonly bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
    public readonly RECT Intersect(RECT o) =>
        new(Math.Max(Left, o.Left), Math.Max(Top, o.Top), Math.Min(Right, o.Right), Math.Min(Bottom, o.Bottom));
}

[StructLayout(LayoutKind.Sequential)]
public struct POINT { public int X, Y; public POINT(int x, int y) { X = x; Y = y; } }

internal static class Native
{
    public delegate bool EnumWindowsProc(nint hwnd, nint l);
    public delegate nint HookProc(int code, nint w, nint l);
    public delegate bool MonitorProc(nint mon, nint dc, ref RECT r, nint l);

    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc p, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint h, int cmd);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(nint h);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint h, uint flags);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint h, uint cmd);
    [DllImport("user32.dll")] public static extern nint WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern bool PrintWindow(nint h, nint dc, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessageW(nint h, uint msg, nint w, nint l);
    [DllImport("user32.dll")] static extern nint SendMessageTimeoutW(nint h, uint msg, nint w, nint l, uint flags, uint ms, out nint result);
    /// <summary>True while the app is too busy to answer, such as when it is still handling a click.</summary>
    public static bool IsBusy(nint h, uint ms = 40) => SendMessageTimeoutW(h, 0, 0, 0, 0, ms, out _) == 0;
    [DllImport("user32.dll")] public static extern bool SetWindowPos(nint h, nint after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool SetWindowDisplayAffinity(nint h, uint a);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern nint GetWindowLong(nint h, int i);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern nint SetWindowLong(nint h, int i, nint v);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] public static extern short VkKeyScanW(char c);
    [DllImport("user32.dll")] public static extern uint MapVirtualKeyW(uint code, uint type);
    [DllImport("user32.dll", SetLastError = true)] public static extern nint SetWindowsHookExW(int id, HookProc p, nint mod, uint thread);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(nint h);
    [DllImport("user32.dll")] public static extern nint CallNextHookEx(nint h, int code, nint w, nint l);
    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc p, nint l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfoW(nint m, ref MONITORINFO i);
    [DllImport("user32.dll")] public static extern nint MonitorFromWindow(nint h, uint flags);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RegisterHotKey(nint h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint h, int id);
    [DllImport("user32.dll", SetLastError = true)] public static extern nint OpenInputDesktop(uint f, bool inherit, uint access);
    [DllImport("user32.dll")] public static extern nint GetThreadDesktop(uint tid);
    [DllImport("user32.dll")] public static extern bool CloseDesktop(nint d);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformationW(nint h, int i, StringBuilder s, int n, out int need);
    [DllImport("user32.dll")] public static extern nint GetDC(nint h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(nint h, nint dc);
    [DllImport("gdi32.dll")] public static extern bool BitBlt(nint d, int x, int y, int w, int h, nint s, int sx, int sy, uint rop);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] public static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint h, uint f, StringBuilder s, ref int n);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(nint p, uint access, out nint tok);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(nint tok, int cls, out int val, int len, out int need);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h, int a, out RECT r, int n);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h, int a, out int v, int n);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(nint h, int a, ref int v, int n);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(nint m, int t, out uint x, out uint y);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MONITORINFO { public int cb; public RECT Monitor, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public InputUnion u; }
    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public nint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public nint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public nint dwExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public nint dwExtraInfo; }

    public const int GWL_EXSTYLE = -20;
    public const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    public static string Title(nint h) { var s = new StringBuilder(512); GetWindowTextW(h, s, 512); return s.ToString(); }
    public static string Class(nint h) { var s = new StringBuilder(256); GetClassNameW(h, s, 256); return s.ToString(); }
    public static uint Pid(nint h) { GetWindowThreadProcessId(h, out var p); return p; }

    public static RECT Bounds(nint h)
    {
        // The DWM frame leaves out the invisible resize border GetWindowRect includes.
        if (DwmGetWindowAttribute(h, 9, out RECT r, Marshal.SizeOf<RECT>()) == 0 && !r.IsEmpty) return r;
        GetWindowRect(h, out r);
        return r;
    }

    public static bool IsCloaked(nint h) => DwmGetWindowAttribute(h, 14, out int v, 4) == 0 && v != 0;

    public static string ProcessPath(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == 0) return "";
        try { var s = new StringBuilder(1024); int n = 1024; return QueryFullProcessImageNameW(h, 0, s, ref n) ? s.ToString() : ""; }
        finally { CloseHandle(h); }
    }

    /// <summary>True when the process runs as administrator, so Windows drops our input to it.</summary>
    public static bool IsElevated(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid);
        if (h == 0) return false;
        try
        {
            if (!OpenProcessToken(h, 8, out var tok)) return Marshal.GetLastWin32Error() == 5;
            try { return GetTokenInformation(tok, 20, out var v, 4, out _) && v != 0; }
            finally { CloseHandle(tok); }
        }
        finally { CloseHandle(h); }
    }

    static string DesktopName(nint d) { var s = new StringBuilder(256); return GetUserObjectInformationW(d, 2, s, 512, out _) ? s.ToString() : ""; }

    /// <summary>
    /// False on the lock screen, at a UAC prompt, or when running on a hidden desktop:
    /// real mouse and keyboard input must never be sent then.
    /// </summary>
    public static bool OnInputDesktop()
    {
        var input = OpenInputDesktop(0, false, 1);
        if (input == 0) return false;
        try { return DesktopName(input) == DesktopName(GetThreadDesktop(GetCurrentThreadId())); }
        finally { CloseDesktop(input); }
    }

    // ---- command line ----

    [DllImport("kernel32.dll")] static extern nint GetStdHandle(int n);
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
    /// <summary>A windowed program has no console of its own, so typed commands would print nothing.</summary>
    public static void UseCallersConsole() { if (GetStdHandle(-11) is 0 or -1) AttachConsole(-1); }

    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(nint p, int kind, [Out] nint[] info, int size, out int used);
    /// <summary>Ends this helper when the terminal that started it closes.</summary>
    public static void ExitWithParent()
    {
        var info = new nint[6];
        if (NtQueryInformationProcess(-1, 0, info, 48, out _) != 0) return;
        try
        {
            var parent = System.Diagnostics.Process.GetProcessById((int)info[5]);
            _ = parent.WaitForExitAsync().ContinueWith(_ => Environment.Exit(0), TaskScheduler.Default);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { Environment.Exit(0); }
    }
}
