using System.Runtime.InteropServices;

namespace FreeFall;

/// <summary>
/// Sends real mouse and keyboard input, and watches for yours.
/// Anything you do takes priority: input waits until you have been still for a moment.
/// </summary>
public sealed class Input : IDisposable
{
    static readonly nint Mark = 0x46464C4C; // tags our own events so they are never mistaken for yours
    const int QuietMs = 1200;

    readonly Settings _settings;
    long _lastUser, _lastEsc;
    POINT _lastPos;
    Thread? _hookThread;
    uint _hookTid;
    Native.HookProc? _mouse, _key;

    public event Action? DoubleEscape;
    /// <summary>Raised with true while waiting for you to finish using the mouse or keyboard.</summary>
    public event Action<bool>? Yielding;
    /// <summary>Raised on push-to-talk down (true) and up (false).</summary>
    public event Action<bool>? PushToTalk;
    public uint PushToTalkKey { get; set; }
    /// <summary>Set while FreeFall holds the pointer or keyboard, so your input counts as taking over.</summary>
    public bool Driving { get; private set; }

    public Input(Settings settings) => _settings = settings;

    public void StartHooks()
    {
        var ready = new ManualResetEventSlim();
        _hookThread = new Thread(() =>
        {
            _hookTid = Native.GetCurrentThreadId();
            _mouse = OnMouse; _key = OnKey;
            var m = Native.SetWindowsHookExW(14, _mouse, 0, 0);
            var k = Native.SetWindowsHookExW(13, _key, 0, 0);
            ready.Set();
            while (GetMessageW(out var msg, 0, 0, 0) > 0) { }
            Native.UnhookWindowsHookEx(m); Native.UnhookWindowsHookEx(k);
        }) { IsBackground = true, Name = "FreeFall input hooks", Priority = ThreadPriority.AboveNormal };
        _hookThread.Start();
        ready.Wait(2000);
    }

    [StructLayout(LayoutKind.Sequential)] struct MSG { public nint h; public uint m; public nint w, l; public uint t; public POINT p; }
    [DllImport("user32.dll")] static extern int GetMessageW(out MSG m, nint h, uint a, uint b);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint t, uint m, nint w, nint l);

    public void Dispose() { if (_hookTid != 0) PostThreadMessageW(_hookTid, 0x12, 0, 0); }

    nint OnMouse(int code, nint w, nint l)
    {
        if (code >= 0)
        {
            var s = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(l);
            if (s.dwExtraInfo != Mark)
            {
                // Ignore sensor jitter: only a real movement or a button counts.
                var moved = Math.Abs(s.pt.X - _lastPos.X) + Math.Abs(s.pt.Y - _lastPos.Y);
                if ((int)w != 0x200 || moved > 4) { Interlocked.Exchange(ref _lastUser, Environment.TickCount64); _lastPos = s.pt; }
            }
            else _lastPos = s.pt;
        }
        return Native.CallNextHookEx(0, code, w, l);
    }

    nint OnKey(int code, nint w, nint l)
    {
        if (code >= 0)
        {
            var s = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(l);
            if (s.dwExtraInfo != Mark)
            {
                var down = (int)w is 0x100 or 0x104;
                if (PushToTalkKey != 0 && s.vkCode == PushToTalkKey) { PushToTalk?.Invoke(down); return 1; }
                Interlocked.Exchange(ref _lastUser, Environment.TickCount64);
                if (down && s.vkCode == 0x1B)
                {
                    var now = Environment.TickCount64;
                    if (now - _lastEsc < 1000) { _lastEsc = 0; ThreadPool.QueueUserWorkItem(_ => DoubleEscape?.Invoke()); }
                    else _lastEsc = now;
                }
                else if (down) _lastEsc = 0;
            }
        }
        return Native.CallNextHookEx(0, code, w, l);
    }

    public long SinceUserMs => Environment.TickCount64 - Interlocked.Read(ref _lastUser);

    /// <summary>Waits until you have let go of the mouse and keyboard.</summary>
    public async Task WaitForQuiet(CancellationToken ct)
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("FREEFALL_NO_INPUT") == "1") throw new ToolError("Real input is switched off for this test run.");
#endif
        if (!Native.OnInputDesktop())
            throw new ToolError("The screen is locked or a Windows security prompt is open, so mouse and keyboard input is not possible right now.");
        if (SinceUserMs >= QuietMs) return;
        Yielding?.Invoke(true);
        try { while (SinceUserMs < QuietMs) await Task.Delay(60, ct); }
        finally { Yielding?.Invoke(false); }
    }

    long _lastOwn;
    /// <summary>Whether FreeFall itself pressed something this recently. Guards the approval buttons.</summary>
    public bool OwnInputWithin(int ms) => Environment.TickCount64 - Interlocked.Read(ref _lastOwn) < ms;

    void Send(params Native.INPUT[] inputs)
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("FREEFALL_NO_INPUT") == "1") throw new ToolError("Real input is switched off for this test run.");
#endif
        Interlocked.Exchange(ref _lastOwn, Environment.TickCount64);
        if (!Native.OnInputDesktop()) throw new ToolError("Input is not possible while the screen is locked.");
        var n = Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Native.INPUT>());
        if (n != inputs.Length) throw new ToolError("Windows blocked the input. The window may be running as administrator.");
    }

    static Native.INPUT Mouse(uint flags, int x = 0, int y = 0, int data = 0) =>
        new() { type = 0, u = new() { mi = new() { dx = x, dy = y, mouseData = unchecked((uint)data), dwFlags = flags, dwExtraInfo = Mark } } };
    static Native.INPUT Key(ushort vk, bool up, ushort scan = 0, uint extra = 0) =>
        new() { type = 1, u = new() { ki = new() { wVk = vk, wScan = scan, dwFlags = (up ? 2u : 0) | extra, dwExtraInfo = Mark } } };

    static Native.INPUT MoveTo(int x, int y)
    {
        int vx = Native.GetSystemMetrics(76), vy = Native.GetSystemMetrics(77), vw = Native.GetSystemMetrics(78), vh = Native.GetSystemMetrics(79);
        // Absolute coordinates span the virtual desktop, 0..65535; aim at the pixel's centre.
        return Mouse(0x8001 | 0x4000, (int)(((x - vx) * 65536L + 32768) / Math.Max(1, vw)), (int)(((y - vy) * 65536L + 32768) / Math.Max(1, vh)));
    }

    int GlideMs => _settings.ActionSpeed switch { "deliberate" => 420, "fast" => 0, _ => 110 };
    int KeyGapMs => _settings.ActionSpeed == "deliberate" ? 18 : 0;

    async Task Glide(int x, int y, CancellationToken ct, int? ms = null)
    {
        Native.GetCursorPos(out var from);
        var total = ms ?? GlideMs;
        var steps = total / 10;
        for (int i = 1; i < steps; i++)
        {
            ct.ThrowIfCancellationRequested();
            var t = (double)i / steps; t = t * t * (3 - 2 * t);
            Send(MoveTo((int)(from.X + (x - from.X) * t), (int)(from.Y + (y - from.Y) * t)));
            await Task.Delay(8, ct);
        }
        Send(MoveTo(x, y));
        await Task.Delay(12, ct);
    }

    public async Task Click(int x, int y, string button, int count, string[] mods, CancellationToken ct)
    {
        await Drive(async () =>
        {
            await Glide(x, y, ct);
            (uint d, uint u) = button switch { "right" => (0x8u, 0x10u), "middle" => (0x20u, 0x40u), _ => (0x2u, 0x4u) };
            var held = mods.Select(Keys.Code).ToArray();
            if (held.Length > 0) Send([.. held.Select(k => Key(k, false))]);
            try
            {
                for (int i = 0; i < Math.Clamp(count, 1, 3); i++)
                {
                    // Held for a moment, as a person would: some programs miss an instant click.
                    Send(Mouse(d));
                    try { await Task.Delay(24, CancellationToken.None); } finally { Send(Mouse(u)); }
                    if (count > 1) await Task.Delay(24, CancellationToken.None);
                }
            }
            finally { if (held.Length > 0) Send([.. held.Reverse().Select(k => Key(k, true))]); }
        }, ct);
    }

    public Task Hover(int x, int y, CancellationToken ct) => Drive(() => Glide(x, y, ct), ct);

    public Task Drag(IReadOnlyList<POINT> path, CancellationToken ct) => Drive(async () =>
    {
        await Glide(path[0].X, path[0].Y, ct);
        Send(Mouse(0x2));
        try
        {
            await Task.Delay(60, ct);
            // A drag is stepped even at full speed: many apps ignore a jump.
            foreach (var p in path.Skip(1)) await Glide(p.X, p.Y, ct, Math.Max(GlideMs, path.Count > 6 ? 30 : 160));
            await Task.Delay(60, ct);
        }
        finally { Send(Mouse(0x4)); }
    }, ct);

    public Task Scroll(int x, int y, int notches, bool horizontal, string[] mods, CancellationToken ct) => Drive(async () =>
    {
        await Glide(x, y, ct);
        var held = mods.Select(Keys.Code).ToArray();
        if (held.Length > 0) Send([.. held.Select(k => Key(k, false))]);
        try
        {
            for (int i = 0; i < Math.Min(Math.Abs(notches), 60); i++)
            {
                Send(Mouse(horizontal ? 0x1000u : 0x800u, data: 120 * Math.Sign(notches)));
                await Task.Delay(_settings.ActionSpeed == "deliberate" ? 40 : 6, ct);
            }
        }
        finally { if (held.Length > 0) Send([.. held.Reverse().Select(k => Key(k, true))]); }
    }, ct);

    /// <param name="softBreaks">Use Shift+Enter for line breaks, so a chat box does not send half a message.</param>
    public Task Type(string text, bool softBreaks, CancellationToken ct) => Drive(async () =>
    {
        text = text.ReplaceLineEndings("\n");
        var batch = new List<Native.INPUT>();
        foreach (var c in text)
        {
            if (c == '\n')
            {
                if (softBreaks) batch.AddRange([Key(0x10, false), Key(0x0D, false), Key(0x0D, true), Key(0x10, true)]);
                else batch.AddRange([Key(0x0D, false), Key(0x0D, true)]);
            }
            else if (c == '\t') batch.AddRange([Key(0x09, false), Key(0x09, true)]);
            else batch.AddRange([Key(0, false, c, 4), Key(0, true, c, 4)]);
            if (batch.Count >= (KeyGapMs > 0 ? 2 : 60)) { Send([.. batch]); batch.Clear(); await Task.Delay(Math.Max(KeyGapMs, 4), ct); }
        }
        if (batch.Count > 0) Send([.. batch]);
    }, ct);

    public Task Press(string chord, int times, CancellationToken ct) => Drive(async () =>
    {
        foreach (var part in chord.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var codes = Keys.Parse(part);
            for (int i = 0; i < Math.Clamp(times, 1, 100); i++)
            {
                Send([.. codes.Select(k => Key(k, false, 0, Keys.IsExtended(k) ? 1u : 0)), .. codes.Reverse().Select(k => Key(k, true, 0, Keys.IsExtended(k) ? 1u : 0))]);
                await Task.Delay(Math.Max(KeyGapMs, 10), ct);
            }
        }
    }, ct);

    async Task Drive(Func<Task> work, CancellationToken ct)
    {
        await WaitForQuiet(ct);
        Driving = true;
        try { await work(); } finally { Driving = false; }
    }
}

public static class Keys
{
    static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12, ["win"] = 0x5B, ["windows"] = 0x5B, ["super"] = 0x5B, ["meta"] = 0x5B, ["cmd"] = 0x5B,
        ["enter"] = 0x0D, ["return"] = 0x0D, ["tab"] = 0x09, ["esc"] = 0x1B, ["escape"] = 0x1B, ["space"] = 0x20, ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D, ["ins"] = 0x2D,
        ["home"] = 0x24, ["end"] = 0x23, ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22, ["up"] = 0x26, ["down"] = 0x28, ["left"] = 0x25, ["right"] = 0x27,
        ["arrowup"] = 0x26, ["arrowdown"] = 0x28, ["arrowleft"] = 0x25, ["arrowright"] = 0x27,
        ["capslock"] = 0x14, ["numlock"] = 0x90, ["scrolllock"] = 0x91, ["printscreen"] = 0x2C, ["prtsc"] = 0x2C, ["pause"] = 0x13, ["menu"] = 0x5D, ["apps"] = 0x5D,
        ["plus"] = 0xBB, ["minus"] = 0xBD, ["comma"] = 0xBC, ["period"] = 0xBE, ["playpause"] = 0xB3, ["nexttrack"] = 0xB0, ["prevtrack"] = 0xB1, ["volumeup"] = 0xAF, ["volumedown"] = 0xAE, ["mute"] = 0xAD,
    };

    public static ushort Code(string name) => TryCode(name, out var c) ? c : throw new ToolError($"There is no key called \"{name}\".");

    public static bool TryCode(string name, out ushort code)
    {
        name = name.Trim();
        if (Names.TryGetValue(name, out code)) return true;
        if (name.Length is 2 or 3 && name[0] is 'f' or 'F' && int.TryParse(name.AsSpan(1), out var f) && f is >= 1 and <= 24) { code = (ushort)(0x6F + f); return true; }
        if (name.Length == 1)
        {
            var c = char.ToUpperInvariant(name[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') { code = c; return true; }
            var scan = Native.VkKeyScanW(name[0]);
            if (scan != -1) { code = (ushort)(scan & 0xFF); return true; }
        }
        code = 0;
        return false;
    }

    /// <summary>Reads "ctrl+shift+s". A lone or trailing plus is the plus key.</summary>
    public static ushort[] Parse(string chord)
    {
        if (chord == "+") return [Names["plus"]];
        var trailing = chord.EndsWith("++");
        var parts = (trailing ? chord[..^2] : chord).Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (trailing) parts.Add("plus");
        if (parts.Count == 0) throw new ToolError("No key was given.");
        return [.. parts.Select(Code)];
    }

    public static bool IsExtended(ushort vk) => vk is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2D or 0x2E or 0x5B or 0x5D;

    /// <summary>Splits a shortcut such as "Ctrl+Shift+Space" into what RegisterHotKey wants.</summary>
    public static (uint Mods, uint Key)? Hotkey(string text)
    {
        uint mods = 0, key = 0;
        foreach (var p in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!TryCode(p, out var c)) return null;
            switch (c)
            {
                case 0x12: mods |= 1; break;
                case 0x11: mods |= 2; break;
                case 0x10: mods |= 4; break;
                case 0x5B: mods |= 8; break;
                default: if (key != 0) return null; key = c; break;
            }
        }
        var isFunctionKey = key is >= 0x70 and <= 0x87;
        return key == 0 || (mods == 0 && !isFunctionKey) ? null : (mods, key);
    }
}
