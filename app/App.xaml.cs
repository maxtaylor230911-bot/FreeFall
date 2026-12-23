using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using FreeFall.UI;
using Microsoft.Win32;

namespace FreeFall;

public partial class App : Application, IFace
{
    const int HotkeyId = 0x4646, TestId = 0x4647;
    readonly CancellationTokenSource _quit = new();
    readonly List<(string Client, StreamWriter To, SemaphoreSlim Gate)> _followers = [];
    readonly List<Overlay> _sheets = [];
    System.Windows.Forms.NotifyIcon? _tray;
    SettingsWindow? _settingsWindow;
    string _client = "", _lastState = "";
    volatile bool _talkHeld;

    public Settings Settings { get; } = Settings.Load();
    public Session Session { get; private set; } = null!;
    public Voice Voice { get; private set; } = null!;
    public Bar Bar { get; private set; } = null!;

    public void Boot(bool hidden)
    {
        InitializeComponent();
        DispatcherUnhandledException += (_, e) => { ActionLog.Write("crash", e.Exception.ToString()); e.Handled = true; Bar?.Note("Something went wrong. Details are in the activity log."); };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ActionLog.Write("crash", e.ExceptionObject.ToString()!);
        TaskScheduler.UnobservedTaskException += (_, e) => { ActionLog.Write("crash", e.Exception.ToString()); e.SetObserved(); };
        ActionLog.Trim();
        Theme();
        SystemEvents.UserPreferenceChanged += (_, e) => { if (e.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(() => Theme()); };
        SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(() => { foreach (var o in _sheets) o.Close(); _sheets.Clear(); Bar.Place(); });

        var input = new Input(Settings);
        Voice = new(Settings);
        Session = new(Settings, this, input);
        Bar = new(this);
        new WindowInteropHelper(Bar).EnsureHandle();
        input.DoubleEscape += StopTask;
        input.PushToTalk += down =>
        {
            if (down == _talkHeld) return; // a held key repeats
            _talkHeld = down;
            _ = Task.Run(() => { if (down) _ = MicOn(); else Voice.Stop(); });
        };
        input.StartHooks();
        Session.Changed += () => Dispatcher.BeginInvoke(OnChanged);
        Session.Terminal += Handoff;
        Voice.Changed += () => Dispatcher.BeginInvoke(OnChanged);
        Voice.Note += t => Dispatcher.BeginInvoke(() => Bar.Note(t));
        Voice.Heard += t => Dispatcher.BeginInvoke(() => OnHeard(t));
        HwndSource.FromHwnd(Bar.Hwnd)!.AddHook(OnMessage);
        Apply(voiceChanged: true, brainChanged: false);
        Tray();
        Session.Start();
        _ = Ipc.Serve(OnCommand, _quit.Token);
        if (!hidden) Bar.Summon(true);
        Bar.Refresh();
    }

    // ---- look ----

    static bool Dark() => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    void Theme() => Theme(Dark());
    internal void Theme(bool dark)
    {
        void Set(string k, string light, string darkColor) => Resources[k] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? darkColor : light));
        Set("Back", "#F9F9F9", "#2B2B2B"); Set("Line", "#C8C8C8", "#4A4A4A"); Set("Soft", "#EFEFEF", "#363636"); Set("Press", "#E0E0E0", "#454545");
        Set("Ink", "#1B1B1B", "#F2F2F2"); Set("Dim", "#5F5F5F", "#ABABAB"); Set("Accent", "#2F6DB5", "#6FA8E0"); Set("OnAccent", "#FFFFFF", "#10202F");
        Set("Warn", "#9A6700", "#D9A441"); Set("Danger", "#B3261E", "#F0857D");
        _dark = dark;
#pragma warning disable WPF0001
        ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        // The standard controls take the Windows accent colour, which may be red. Here red means danger, so use ours.
        if (!SystemParameters.HighContrast)
        {
            Color[] windows = [SystemColors.AccentColor, SystemColors.AccentColorLight1, SystemColors.AccentColorLight2, SystemColors.AccentColorLight3, SystemColors.AccentColorDark1, SystemColors.AccentColorDark2, SystemColors.AccentColorDark3];
            var ours = ((SolidColorBrush)Resources["Accent"]).Color;
            foreach (var d in Resources.MergedDictionaries)
                foreach (var k in d.Keys)
                    if (d[k] is SolidColorBrush b && windows.Any(c => c.R == b.Color.R && c.G == b.Color.G && c.B == b.Color.B)) Resources[k] = new SolidColorBrush(Color.FromArgb(b.Color.A, ours.R, ours.G, ours.B)) { Opacity = b.Opacity };
        }
    }
    bool _dark;
    public void DarkTitle(Window w) { int on = _dark ? 1 : 0; Native.DwmSetWindowAttribute(new WindowInteropHelper(w).Handle, 20, ref on, 4); }

    // ---- shortcut, tray, settings ----

    nint OnMessage(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg == 0x312 && w == HotkeyId) { handled = true; if (Bar.IsVisible && Bar.IsActive) Bar.Hide(); else Bar.Summon(true); }
        return 0;
    }

    bool Register(string text, int id) => Keys.Hotkey(text) is { } k && Native.RegisterHotKey(Bar.Hwnd, id, k.Mods | 0x4000, k.Key);
    public bool CanUse(string text) { var ok = Register(text, TestId); if (ok) Native.UnregisterHotKey(Bar.Hwnd, TestId); return ok; }

    public void Apply(bool voiceChanged, bool brainChanged)
    {
        Native.UnregisterHotKey(Bar.Hwnd, HotkeyId);
        if (!Register(Settings.Shortcut, HotkeyId)) Bar.Note($"{Settings.Shortcut} is used by another program. Choose a different shortcut in Settings.");
        if (voiceChanged)
        {
            Voice.Stop();
            Session.Input.PushToTalkKey = Settings.MicMode == "hold" && Keys.TryCode(Settings.TalkKey, out var c) ? c : 0u;
        }
        if (brainChanged) Session.Reload();
        Bar.Refresh();
    }

    void Tray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open FreeFall", null, (_, _) => Bar.Summon(true));
        menu.Items.Add("Settings", null, (_, _) => OpenSettings());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Quit());
        using var icon = GetResourceStream(new Uri("pack://application:,,,/FreeFall;component/freefall.ico")).Stream;
        _tray = new() { Icon = new System.Drawing.Icon(icon, 16, 16), Text = "FreeFall", ContextMenuStrip = menu, Visible = Native.OnInputDesktop() };
        _tray.MouseClick += (_, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) Bar.Summon(true); };
    }

    public void OpenSettings()
    {
        if (_settingsWindow is not null) { _settingsWindow.Activate(); return; }
        _settingsWindow = new(this);
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show(); _settingsWindow.Activate();
    }

    public void OpenFolder(string dir)
    {
        Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = false })?.Dispose();
    }

    public void Quit()
    {
        _quit.Cancel();
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        Voice.Dispose(); Session.Dispose(); Session.Input.Dispose();
        Shutdown();
    }

    // ---- voice ----

    public void ToggleMic()
    {
        if (Voice.Listening) { Voice.Stop(); return; }
        if (Settings.MicMode == "hold") { Bar.Note($"Hold {Settings.TalkKey} to talk."); return; }
        _ = Task.Run(MicOn);
    }

    async Task MicOn()
    {
        try
        {
            await Voice.Start();
            // The key may have been let go while the microphone was still opening.
            if (Settings.MicMode == "hold" && !_talkHeld) { Voice.Stop(); return; }
            await Dispatcher.BeginInvoke(() => { if (Voice.Listening) Bar.Note(""); Bar.Summon(false); });
        }
        catch (ToolError e) { await Dispatcher.BeginInvoke(() => Bar.Note(e.Message)); }
        catch (Exception e) { ActionLog.Write("crash", e.ToString()); await Dispatcher.BeginInvoke(() => Bar.Note("Speech recognition could not start: " + e.Message)); }
    }

    internal void OnHeard(string text)
    {
        // "Stop" is acted on here, without waiting for the model.
        if (Bar.Asking)
        {
            // A voice in the room can refuse, but only a click can allow.
            if (Voice.IsNo(text)) Bar.Answer(new(false, Voice.IsStop(text) || text.Split(' ').Length < 3 ? null : text));
            else Bar.Note("Click Allow to go ahead, or say no.");
            return;
        }
        if (Voice.IsStop(text)) { if (Session.Busy) StopTask(); return; }
        Bar.Submit(text);
    }

    public void StopTask() => _ = Task.Run(Session.Stop);

    void OnChanged()
    {
        Bar.Refresh();
        Tell();
    }

    // ---- terminal ----

    string State()
    {
        var s = Session;
        return new JsonObject
        {
            ["state"] = Bar.Asking ? "asking" : s.Paused ? "paused" : s.Mood switch { Mood.Idle => s.Watches.Current.Count > 0 ? "watching" : "ready", Mood.Error => "problem", _ => "working" },
            ["step"] = Text.Clip(Bar.Asking ? "waiting for your answer" : s.LastStep, 60), ["mic"] = Voice.Listening
        }.ToJsonString();
    }

    void Tell()
    {
        var now = State();
        if (now == _lastState) return;
        _lastState = now;
        lock (_followers) foreach (var f in _followers) _ = Write(f, now);
    }

    async Task Write((string Client, StreamWriter To, SemaphoreSlim Gate) f, string line)
    {
        await f.Gate.WaitAsync();
        try { await f.To.WriteLineAsync(line); } catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { lock (_followers) _followers.Remove(f); }
        finally { f.Gate.Release(); }
    }

    bool Handoff(string prompt)
    {
        lock (_followers)
        {
            // Goes to the terminal that opened FreeFall last, or the only one there is.
            var i = _followers.FindLastIndex(f => f.Client == _client);
            if (i < 0) i = _followers.Count - 1;
            if (i < 0) return false;
            _ = Write(_followers[i], new JsonObject { ["prompt"] = prompt }.ToJsonString());
            return true;
        }
    }

    async Task OnCommand(JsonElement c, StreamWriter w, CancellationToken ct)
    {
        string S(string k) => c.TryGetProperty(k, out var v) ? v.GetString() ?? "" : "";
        if (S("client").Length > 0 && S("cmd") != "follow") _client = S("client");
        switch (S("cmd"))
        {
            case "follow":
                var f = (S("client"), w, new SemaphoreSlim(1));
                lock (_followers) _followers.Add(f);
                await Write(f, await Dispatcher.InvokeAsync(State));
                return;
            case "open": await Dispatcher.InvokeAsync(() => Bar.Summon(true)); break;
            case "toggle": await Dispatcher.InvokeAsync(() => { if (Bar.IsVisible) Bar.Hide(); else Bar.Summon(true); }); break;
            case "say": await Dispatcher.InvokeAsync(() => { Bar.Summon(false); Bar.Submit(S("text")); }); break;
            case "stop": StopTask(); break;
            case "settings": await Dispatcher.InvokeAsync(OpenSettings); break;
            case "state": await w.WriteLineAsync(await Dispatcher.InvokeAsync(State)); return;
            case "quit": await w.WriteLineAsync("{\"ok\":true}"); await Dispatcher.InvokeAsync(Quit); return;
            default: await w.WriteLineAsync("{\"ok\":false}"); return;
        }
        await w.WriteLineAsync("{\"ok\":true}");
    }

    // ---- IFace: called from the session's threads ----

#if DEBUG
    /// <summary>Answers approvals in automated tests. Not compiled into releases.</summary>
    internal static Func<Approval, Decision>? TestAnswer = Environment.GetEnvironmentVariable("FREEFALL_TEST_ANSWER") switch { "allow" => _ => new(true), "deny" => _ => new(false), _ => null };
#endif

    Task<Decision> IFace.Ask(Approval a, CancellationToken ct)
    {
#if DEBUG
        if (TestAnswer is { } t) return Task.FromResult(t(a));
#endif
        return Dispatcher.InvokeAsync(() => Bar.AskAbout(a, ct)).Task.Unwrap();
    }

    List<Overlay> Sheets()
    {
        if (_sheets.Count == 0) foreach (var m in Screen.Monitors()) { var o = new Overlay(m); o.Show(); _sheets.Add(o); }
        return _sheets;
    }
    Overlay? Sheet(RECT r) => Sheets().FirstOrDefault(o => o.Holds(r)) ?? Sheets().FirstOrDefault();

    void IFace.Pulse(RECT area) => Dispatcher.BeginInvoke(() => { if (!area.IsEmpty) Sheet(area)?.Pulse(area); });
    void IFace.Draw(bool clear, IReadOnlyList<Mark> marks) => Dispatcher.Invoke(() =>
    {
        if (clear) foreach (var o in _sheets) o.Clear();
        foreach (var m in marks) Sheet(m.Area)?.Add(m);
    });
    void IFace.Restyle(string? text, string? background, double? size) => Dispatcher.BeginInvoke(() => Bar.Restyle(text, background, size));
    Task IFace.StepAside(bool aside) => Dispatcher.InvokeAsync(() => Bar.Aside(aside)).Task;
    Task IFace.SetClipboard(string text) => Dispatcher.InvokeAsync(() =>
    {
        try { Clipboard.SetDataObject(text, true); } catch (System.Runtime.InteropServices.COMException) { throw new ToolError("Another program is using the clipboard. Try again."); }
    }).Task;
}
