using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace FreeFall.UI;

/// <summary>The strip at the top of the screen. It grows to show replies and, when needed, the approval card.</summary>
public partial class Bar : Window
{
    readonly App _app;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(70) };
    TaskCompletionSource<Decision>? _ask;
    long _askedAt;
    nint _before;
    string _note = "";
    int _aside;

    public Bar(App app)
    {
        _app = app;
        InitializeComponent();
        Entry.TextChanged += (_, _) => { Hint.Visibility = Entry.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; };
        Entry.PreviewKeyDown += OnEntryKey;
        Entry.PreviewMouseDown += (_, _) => { if (!IsActive) TakeFocus(); };
        Handle.MouseLeftButtonDown += OnDrag;
        Deactivated += (_, _) => SetStyle(Native.WS_EX_NOACTIVATE, true);
        _tick.Tick += (_, _) => Beat();
    }

    public nint Hwnd { get; private set; }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Hwnd = new WindowInteropHelper(this).Handle;
        SetStyle(Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW, true);
        // Keep our own bar out of the pictures the model sees.
        Native.SetWindowDisplayAffinity(Hwnd, Native.WDA_EXCLUDEFROMCAPTURE);
        Place();
        _tick.Start();
    }

    void SetStyle(long bits, bool on)
    {
        var s = (long)Native.GetWindowLong(Hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLong(Hwnd, Native.GWL_EXSTYLE, (nint)(on ? s | bits : s & ~bits));
    }

    public void Place()
    {
        var a = SystemParameters.WorkArea;
        Left = _app.Settings.Position switch { "left" => a.Left, "right" => a.Right - Width, _ => a.Left + (a.Width - Width) / 2 };
        Top = a.Top;
    }

    void OnDrag(object s, MouseButtonEventArgs e)
    {
        DragMove();
        var a = SystemParameters.WorkArea;
        var mid = Left + Width / 2 - a.Left;
        _app.Settings.Position = mid < a.Width / 3 ? "left" : mid > a.Width * 2 / 3 ? "right" : "center";
        _app.Settings.Save();
        Place();
    }

    /// <summary>Shows the bar ready for typing. Called for the shortcut, the tray icon and the terminal button.</summary>
    public void Summon(bool focus)
    {
        if (!IsVisible) { Opacity = 0; Show(); BeginAnimation(OpacityProperty, Ease(1, 120)); }
        if (focus) TakeFocus();
    }

    void TakeFocus()
    {
        var front = Native.GetForegroundWindow();
        if (front != Hwnd) _before = front;
        SetStyle(Native.WS_EX_NOACTIVATE, false);
        Activate();
        Native.SetForegroundWindow(Hwnd);
        Entry.Focus();
        Keyboard.Focus(Entry);
    }

    void GiveBackFocus()
    {
        if (IsActive && _before != 0 && Native.IsWindow(_before)) Native.SetForegroundWindow(_before);
        SetStyle(Native.WS_EX_NOACTIVATE, true);
    }

    void OnEntryKey(object s, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            var t = Entry.Text.Trim();
            if (t.Length == 0) return;
            Entry.Clear();
            GiveBackFocus();
            Submit(t);
        }
    }

    public void Submit(string text)
    {
        _note = "";
        if (_ask is not null) { Answer(new(false, text)); return; }
        _ = Task.Run(() => _app.Session.Say(text));
    }

    void OnMinimize(object s, RoutedEventArgs e) { GiveBackFocus(); Hide(); }
    void OnSettings(object s, RoutedEventArgs e) => _app.OpenSettings();
    void OnMic(object s, RoutedEventArgs e) => _app.ToggleMic();
    void OnStop(object s, RoutedEventArgs e) => _app.StopTask();
    void OnCancelWatch(object s, RoutedEventArgs e) => _app.Session.Watches.Remove((int)((Button)s).Tag);

    public void Note(string text) { _note = text; Refresh(); }

    public void Refresh()
    {
        var s = _app.Session;
        var asking = _ask is not null;
        StopButton.Visibility = s.Busy ? Visibility.Visible : Visibility.Collapsed;
        Hint.Text = asking ? "Or say what to do instead" : _app.Voice.Listening ? "Listening" : "Tell FreeFall what to do";
        var on = _app.Voice.Listening;
        MicButton.Content = on ? "\uE720" : "\uEC54";
        MicButton.Foreground = (Brush)FindResource(on ? "Accent" : "Ink");
        MicButton.ToolTip = on ? "Mute" : _app.Settings.MicMode == "hold" ? $"Hold {_app.Settings.TalkKey} to talk" : "Talk";
        System.Windows.Automation.AutomationProperties.SetName(MicButton, on ? "Mute microphone" : "Turn microphone on");
        Dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, s.Paused || asking ? "Warn" : s.Mood switch { Mood.Error => "Danger", Mood.Idle => "Dim", _ => "Accent" });
        var step = s.Paused ? "Paused while you use the mouse or keyboard" : asking ? "Waiting for your answer" : _note.Length > 0 ? _note
            : s.LastStep.Length > 0 ? s.LastStep : s.Mood == Mood.Thinking && s.LastReply.Length == 0 ? "Looking" : "";
        StepText.Text = step; StepText.Visibility = step.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReplyText.Text = s.LastReply; ReplyText.Visibility = s.LastReply.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ReplyText.Margin = new Thickness(0, step.Length > 0 && s.LastReply.Length > 0 ? 3 : 0, 0, 0);
        WatchList.ItemsSource = s.Watches.Current;
        Relayout();
    }

    /// <summary>A gentle pulse on the dot shows it is alive; the microphone fades with your voice.</summary>
    void Beat()
    {
        if (!IsVisible) return;
        var s = _app.Session;
        Dot.Opacity = s.Mood is Mood.Thinking or Mood.Acting ? 0.55 + 0.45 * Math.Sin(Environment.TickCount64 / 180.0) : 1;
        MicButton.Opacity = _app.Voice.Listening ? 0.55 + 0.45 * _app.Voice.Level : 1;
    }

    static DoubleAnimation Ease(double to, int ms) => new(to, TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? ms : 1)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };

    void Relayout()
    {
        Talk.IsOpen = StepText.Visibility == Visibility.Visible || ReplyText.Visibility == Visibility.Visible || WatchList.HasItems;
        Card.IsOpen = _ask is not null;
    }

    // ---- approval ----

    public bool Asking => _ask is not null;

    public Task<Decision> AskAbout(Approval a, CancellationToken ct)
    {
        var t = new TaskCompletionSource<Decision>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ask = t;
        Ask.Text = a.Risk.Title;
        Will.Text = a.Will;
        // The rules' own warning always shows, whatever the model wrote.
        Could.Text = string.Join("\n", new[] { a.Could, a.Risk.Could }.Concat(a.Also).Where(x => x.Trim().Length > 0).Distinct());
        Detail.Text = a.Detail;
        DetailScroll.ScrollToTop();
        Similar.Visibility = a.Risk.Repeatable ? Visibility.Visible : Visibility.Collapsed;
        Similar.ToolTip = $"Don't ask again about this kind of action in {a.App} until FreeFall closes";
        Undo.Text = a.Risk.Undoable ? "Can usually be undone" : a.Risk == RiskRules.Declared ? "Check before you allow this" : "Can't be undone";
        Undo.SetResourceReference(TextBlock.ForegroundProperty, a.Risk.Undoable ? "Dim" : a.Risk == RiskRules.Declared ? "Warn" : "Danger");
        Stripe.SetResourceReference(Border.BackgroundProperty, a.Risk.Undoable || a.Risk == RiskRules.Declared ? "Warn" : "Danger");
        Yes.IsEnabled = Similar.IsEnabled = false;
        _askedAt = Environment.TickCount64;
        Summon(false);
        Refresh();
        // A short delay, so a click already on its way elsewhere cannot land on Allow.
        var arm = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        arm.Tick += (_, _) => { arm.Stop(); if (_ask == t) Yes.IsEnabled = Similar.IsEnabled = true; };
        arm.Start();
        ct.Register(() => Dispatcher.BeginInvoke(() => { if (_ask == t) { _ask = null; t.TrySetCanceled(ct); Refresh(); } }));
        return t.Task;
    }

    public void Answer(Decision d)
    {
        if (_ask is not { } t) return;
        if (d.Allowed && (Environment.TickCount64 - _askedAt < 600 || _app.Session.Input.OwnInputWithin(400))) return;
        _ask = null;
        Refresh();
        GiveBackFocus();
        t.TrySetResult(d);
    }

    void OnYes(object s, RoutedEventArgs e) => Answer(new(true));
    void OnSimilar(object s, RoutedEventArgs e) => Answer(new(true, null, true));
    void OnNo(object s, RoutedEventArgs e) => Answer(new(false));

    // ---- for the session ----

    /// <summary>Lets the pointer reach whatever is behind the bar while FreeFall uses it.</summary>
    public void Aside(bool on)
    {
        _aside += on ? 1 : -1;
        SetStyle(Native.WS_EX_TRANSPARENT, _aside > 0);
        Panel.Opacity = _aside > 0 ? 0.6 : 1;
    }

    public void Restyle(string? text, string? back, double? size)
    {
        if (Overlay.Parse(text) is { } t) ReplyText.Foreground = new SolidColorBrush(t);
        if (Overlay.Parse(back) is { } b) { ReplyBack.Background = new SolidColorBrush(b); ReplyBack.Padding = new(8, 4, 8, 5); }
        if (size is { } z) { ReplyText.FontSize = Math.Clamp(z, 11, 30); ReplyText.LineHeight = ReplyText.FontSize * 1.42; }
        if (text is "default" or "reset" || back is "default" or "reset")
        {
            ReplyText.SetResourceReference(TextBlock.ForegroundProperty, "Ink"); ReplyBack.Background = null; ReplyBack.Padding = new(0); ReplyText.FontSize = 14; ReplyText.LineHeight = 20;
        }
        Refresh();
    }
}
