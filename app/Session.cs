namespace FreeFall;

public enum Mood { Idle, Thinking, Acting, Yielding, Asking, Error }

public sealed record Approval(Risk Risk, string Will, string Could, string Detail, string App, string[] Also);
public sealed record Decision(bool Allowed, string? Note = null, bool Similar = false);

/// <summary>What the session needs from whatever draws it.</summary>
public interface IFace
{
    Task<Decision> Ask(Approval a, CancellationToken ct);
    void Pulse(RECT area);
    void Draw(bool clear, IReadOnlyList<Mark> marks);
    void Restyle(string? text, string? background, double? size);
    Task StepAside(bool aside);
    Task SetClipboard(string text);
}

/// <summary>One user, one task at a time: takes what you say, runs it, and lets you cut in or stop.</summary>
public sealed class Session : IDisposable
{
    readonly Settings _settings;
    readonly ToolBox _tools;
    readonly McpServer _mcp;
    readonly Brain _brain;
    readonly Queue<string> _said = new();
    readonly HashSet<(string, string)> _allowed = [];
    readonly SemaphoreSlim _one = new(1);
    readonly Lock _gate = new();
    CancellationTokenSource _stop = new();
    bool _paused;

    public IFace Face { get; }
    public Watches Watches { get; }
    public Input Input { get; }
    public Mood Mood { get; private set; }
    public string LastReply { get; private set; } = "";
    public string LastStep { get; private set; } = "";
    public Usage Used => _brain.Used;

    public event Action? Changed;
    public event Func<string, bool>? Terminal;

    public Session(Settings settings, IFace face, Input input)
    {
        _settings = settings; Face = face; Input = input;
        var screen = new Screen(() => settings.HiddenApps);
        _tools = new(this, settings, screen, new Uia(), input);
        _mcp = new(CallTool);
        _brain = new(settings, _mcp);
        Watches = new(OnWatch, () => Changed?.Invoke());
        _brain.Reply += (t, _) => { LastReply = t; Changed?.Invoke(); };
        _brain.Failed += t => { LastReply = t; Set(Mood.Error); };
        _brain.TurnEnded += OnTurnEnded;
        input.Yielding += y => { _paused = y; Changed?.Invoke(); };
    }

    public void Start() { _mcp.Start(); Task.Run(() => { try { _brain.Warm(); } catch (Exception e) { LastReply = e.Message; Set(Mood.Error); } }); }

    public bool Paused => _paused;
    public bool Busy => _brain.Busy || Mood is Mood.Asking or Mood.Thinking or Mood.Acting;
    void Set(Mood m) { Mood = m; Changed?.Invoke(); }

    /// <summary>Takes a request. If one is running, it is steered instead of queued behind.</summary>
    public async Task Say(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        ActionLog.Write("user", text);
        lock (_gate)
        {
            if (_brain.Busy) { _said.Enqueue(text); LastStep = "Heard: " + Text.Clip(text, 80); Changed?.Invoke(); return; }
        }
        await Begin(text);
    }

    async Task Begin(string text, bool fromWatch = false)
    {
        await _one.WaitAsync();
        try
        {
            if (_brain.Busy) { lock (_gate) _said.Enqueue(text); return; }
            CancellationToken stopped;
            lock (_gate) { if (_stop.IsCancellationRequested) { _stop.Dispose(); _stop = new(); } stopped = _stop.Token; }
            LastReply = ""; LastStep = "";
            Set(Mood.Thinking);
            if (!fromWatch) _tools.FollowUser();
            var (view, image) = await Task.Run(_tools.Opening);
            if (stopped.IsCancellationRequested) return; // stopped while still looking
            await _brain.Send($"{(fromWatch ? text : $"The user says: {text}")}\n\n<screen>\n{view}\n</screen>", image, text);
        }
        catch (ToolError e) { LastReply = e.Message; Set(Mood.Error); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or System.IO.IOException or InvalidOperationException) { LastReply = "Could not start Claude Code: " + e.Message; Set(Mood.Error); }
        finally { _one.Release(); }
    }

    void OnTurnEnded()
    {
        if (Mood != Mood.Error && !_stop.IsCancellationRequested) { LastStep = ""; Set(Mood.Idle); } // when stopped, Stop says so
        if (_reloadLater) { _reloadLater = false; Reload(); }
        if (TakeInterjection() is { } more) _ = Task.Run(() => Begin(more));
    }

    void OnWatch(string label, string what, string then)
    {
        ActionLog.Write("watch", new { label, what });
        var text = $"The watch {label} went off: {what} You planned to: {then}";
        if (_brain.Busy) lock (_gate) _said.Enqueue(text); else _ = Task.Run(() => Begin(text, true));
    }

    public bool PeekInterjection() { lock (_gate) return _said.Count > 0; }
    public string? TakeInterjection()
    {
        lock (_gate) { if (_said.Count == 0) return null; var s = string.Join(" ", _said); _said.Clear(); return s; }
    }

    async Task<ToolReply> CallTool(string name, System.Text.Json.JsonElement args, CancellationToken _)
    {
        CancellationToken ct;
        lock (_gate) ct = _stop.Token;
        ct.ThrowIfCancellationRequested();
        if (Mood != Mood.Asking) Set(Mood.Acting);
        Interlocked.Increment(ref _running);
        try { return await _tools.Call(name, args, ct); }
        finally { Interlocked.Decrement(ref _running); if (!ct.IsCancellationRequested && Mood is Mood.Acting) Set(Mood.Thinking); }
    }

    int _running;

    /// <summary>Stops everything. Once it says it is ready again, nothing more will happen on the screen.</summary>
    public async Task Stop()
    {
        lock (_gate) { _said.Clear(); _stop.Cancel(); }
        Face.Draw(true, []);
        await _brain.Interrupt();
        for (int i = 0; i < 100 && Volatile.Read(ref _running) > 0; i++) await Task.Delay(20);
        LastStep = ""; if (LastReply.Length == 0) LastReply = "Stopped.";
        Set(Mood.Idle);
    }

    public bool IsAllowed(Risk r, string app) { lock (_gate) return r.Repeatable && _allowed.Contains((r.Category, app)); }

    public async Task<Decision> Ask(Approval a, CancellationToken ct)
    {
        Set(Mood.Asking);
        try
        {
            var d = await Face.Ask(a, ct);
            if (d is { Allowed: true, Similar: true } && a.Risk.Repeatable) lock (_gate) _allowed.Add((a.Risk.Category, a.App));
            return d;
        }
        finally { if (!ct.IsCancellationRequested) Set(Mood.Acting); }
    }

    public void Step(string s) { LastStep = s; Changed?.Invoke(); }
    public void Pulse(RECT r) => Face.Pulse(r);
    public void Draw(bool clear, IReadOnlyList<Mark> m) => Face.Draw(clear, m);
    public void Restyle(string? t, string? b, double? s) => Face.Restyle(t, b, s);
    public Task StepAside(bool a) => Face.StepAside(a);
    public Task SetClipboard(string t) => Face.SetClipboard(t);
    public bool ToTerminal(string prompt) => Terminal?.Invoke(prompt) == true;

    /// <summary>Applies changed settings: the next request starts a session with them.</summary>
    public void Reload() { if (!_brain.Busy) { _brain.Restart(); Task.Run(() => { try { _brain.Warm(); } catch (ToolError) { } }); } else _reloadLater = true; }
    bool _reloadLater;
    public void Forget() { _brain.Forget(); lock (_gate) _allowed.Clear(); LastReply = ""; LastStep = ""; Set(Mood.Idle); }

    public void Dispose() { _stop.Cancel(); Watches.Dispose(); _brain.Dispose(); _mcp.Dispose(); }
}

public sealed record Watching(int Id, string Label, DateTime Ends);

/// <summary>Things being waited for. Checked on this PC, so waiting costs nothing.</summary>
public sealed class Watches(Action<string, string, string> fired, Action changed) : IDisposable
{
    readonly Dictionary<int, (Watching Info, CancellationTokenSource Stop)> _all = [];
    readonly Lock _gate = new();
    int _next;

    public List<Watching> Current { get { lock (_gate) return [.. _all.Values.Select(v => v.Info)]; } }

    public void Add(string label, Func<string?> test, TimeSpan every, TimeSpan limit, bool repeat, string then)
    {
        var stop = new CancellationTokenSource();
        int id;
        lock (_gate)
        {
            if (_all.Count >= 10) throw new ToolError("Ten watches are already running. Cancel one first.");
            id = ++_next;
            _all[id] = (new(id, label, DateTime.Now + limit), stop);
        }
        changed();
        _ = Task.Run(async () =>
        {
            var end = DateTime.Now + limit;
            try
            {
                while (true)
                {
                    await Task.Delay(every, stop.Token);
                    string? hit;
                    try { hit = test(); } catch (ToolError e) { hit = e.Message; repeat = false; }
                    if (hit is not null) { if (!repeat) Remove(id); fired(label, hit, then); if (!repeat) return; }
                    if (DateTime.Now >= end) { Remove(id); fired(label, "nothing happened before the time limit.", "tell the user it did not happen"); return; }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { ActionLog.Write("crash", e.ToString()); Remove(id); fired(label, "the check stopped working.", "tell the user"); }
        });
    }

    public void Remove(int id)
    {
        lock (_gate) if (_all.Remove(id, out var w)) w.Stop.Cancel();
        changed();
    }

    public void Dispose() { lock (_gate) { foreach (var w in _all.Values) w.Stop.Cancel(); _all.Clear(); } }
}
