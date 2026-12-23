using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace FreeFall.UI;

/// <summary>Settings are saved when the window closes, and take effect straight away.</summary>
public partial class SettingsWindow : Window
{
    readonly App _app;
    string _shortcut;
    readonly string _facts;

    public SettingsWindow(App app)
    {
        _app = app;
        var s = app.Settings;
        _shortcut = s.Shortcut;
        InitializeComponent();
        SourceInitialized += (_, _) => app.DarkTitle(this);
        (s.Model switch { "haiku" => ModelHaiku, "opus" => ModelOpus, _ => ModelSonnet }).IsChecked = true;
        (s.ActionSpeed switch { "deliberate" => SpeedDeliberate, "fast" => SpeedFast, _ => SpeedBalanced }).IsChecked = true;
        KeepPointer.IsChecked = s.KeepPointerFree;
        Shortcut.Text = s.Shortcut;
        Instructions.Text = s.Instructions;
        (s.AskBefore == "every" ? AskEvery : AskImpactful).IsChecked = true;
        Mics.Items.Add("Windows default");
        foreach (var m in Voice.Microphones()) Mics.Items.Add(m);
        Mics.SelectedItem = s.Microphone.Length > 0 && Mics.Items.Contains(s.Microphone) ? s.Microphone : "Windows default";
        (s.MicMode == "hold" ? MicHold : MicOpen).IsChecked = true;
        foreach (var k in new[] { "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "Pause", "ScrollLock", "Insert" }) TalkKey.Items.Add(k);
        if (!TalkKey.Items.Contains(s.TalkKey)) TalkKey.Items.Add(s.TalkKey);
        TalkKey.SelectedItem = s.TalkKey;
        (s.SpeechModel == "accurate" ? SpeechAccurate : SpeechFast).IsChecked = true;
        English.IsChecked = s.EnglishOnly;
        Hidden.Text = string.Join("\n", s.HiddenApps);
        Facts.Text = _facts = string.Join("\n", Memory.All());
        ShowUsage();
        Closing += (_, _) => Save();
    }

    void ShowUsage()
    {
        var u = _app.Session.Used;
        UsageText.Text = u.Turns == 0 ? "No requests since FreeFall started." : $"{u.Turns} request{(u.Turns == 1 ? "" : "s")} since FreeFall started, using {u.Input:N0} input and {u.Output:N0} output tokens. Most input is re-read from cache, which counts for much less.";
    }

    internal void Show(int page) => Nav.SelectedIndex = page;

    void OnNav(object s, SelectionChangedEventArgs e)
    {
        if (Pages is null) return;
        for (int i = 0; i < Pages.Children.Count; i++) Pages.Children[i].Visibility = i == Nav.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
    }

    void OnShortcut(object s, KeyEventArgs e)
    {
        var k = e.Key == Key.System ? e.SystemKey : e.Key;
        if (k == Key.Tab && Keyboard.Modifiers is ModifierKeys.None or ModifierKeys.Shift) return;
        e.Handled = true;
        if (k is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin) return;
        var name = k switch { Key.Space => "Space", >= Key.A and <= Key.Z => k.ToString(), >= Key.D0 and <= Key.D9 => k.ToString()[1..], >= Key.F1 and <= Key.F24 => k.ToString(), Key.Insert => "Insert", Key.Home => "Home", Key.End => "End", Key.Pause => "Pause", _ => null };
        if (name is null) { ShortcutNote.Text = "That key can't be used. Try a letter, number, Space or a function key."; return; }
        var m = Keyboard.Modifiers;
        var text = string.Concat((m & ModifierKeys.Control) != 0 ? "Ctrl+" : "", (m & ModifierKeys.Alt) != 0 ? "Alt+" : "", (m & ModifierKeys.Shift) != 0 ? "Shift+" : "", (m & ModifierKeys.Windows) != 0 ? "Win+" : "", name);
        if (Keys.Hotkey(text) is null) { ShortcutNote.Text = "Add Ctrl, Alt, Shift or Win."; return; }
        if (text != _app.Settings.Shortcut && !_app.CanUse(text)) { ShortcutNote.Text = $"{text} is already used by another program."; return; }
        _shortcut = text; Shortcut.Text = text;
        ShortcutNote.Text = "Saved when you close this window.";
    }

    static string[] Lines(string t) => [.. t.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).Distinct()];

    internal void Save()
    {
        var s = _app.Settings;
        var before = (s.Model, s.Instructions, s.SpeechModel, s.EnglishOnly, s.Microphone, s.MicMode, s.TalkKey);
        s.Model = ModelHaiku.IsChecked == true ? "haiku" : ModelOpus.IsChecked == true ? "opus" : "sonnet";
        s.ActionSpeed = SpeedDeliberate.IsChecked == true ? "deliberate" : SpeedFast.IsChecked == true ? "fast" : "balanced";
        s.KeepPointerFree = KeepPointer.IsChecked == true;
        s.Shortcut = _shortcut;
        s.Instructions = Instructions.Text.Trim();
        s.AskBefore = AskEvery.IsChecked == true ? "every" : "impactful";
        s.Microphone = Mics.SelectedIndex <= 0 ? "" : (string)Mics.SelectedItem;
        s.MicMode = MicHold.IsChecked == true ? "hold" : "open";
        s.TalkKey = (string)TalkKey.SelectedItem;
        s.SpeechModel = SpeechAccurate.IsChecked == true ? "accurate" : "fast";
        s.EnglishOnly = English.IsChecked == true;
        s.HiddenApps = [.. Lines(Hidden.Text)];
        s.Save();
        var facts = Facts.Text != _facts;
        if (facts) { Memory.Reset(); foreach (var f in Lines(Facts.Text)) Memory.Add(f); }
        _app.Apply(voiceChanged: before.SpeechModel != s.SpeechModel || before.EnglishOnly != s.EnglishOnly || before.Microphone != s.Microphone || before.MicMode != s.MicMode || before.TalkKey != s.TalkKey,
            brainChanged: facts || before.Model != s.Model || before.Instructions != s.Instructions);
    }

    void OnLogs(object s, RoutedEventArgs e) => _app.OpenFolder(ActionLog.Dir);
    void OnBackups(object s, RoutedEventArgs e) => _app.OpenFolder(Files.BackupDir);
    void OnForget(object s, RoutedEventArgs e) { _app.Session.Forget(); UsageText.Text = "Started afresh."; }
}
