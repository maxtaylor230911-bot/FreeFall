using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FreeFall;

public sealed record ToolReply(string Text, Shot? Image = null, bool IsError = false);
public sealed record Mark(string Kind, RECT Area, POINT To, string Text, string Color);

/// <summary>The tools Claude drives the PC with, and the checks every one of them passes through.</summary>
public sealed class ToolBox(Session session, Settings settings, Screen screen, Uia uia, Input input)
{
    readonly Dictionary<nint, Dictionary<int, string>> _seen = [];
    readonly Dictionary<nint, string> _typed = [];
    Shot? _lastShot;
    nint _target;

    public static readonly string Definitions = """
    [
     {"name":"look","description":"Read the screen. Returns the current window's controls with ids (e12), and a picture when asked or when the window exposes few controls. Use find to search a long window, including parts scrolled out of view.",
      "inputSchema":{"type":"object","properties":{
        "window":{"type":"string","description":"Window id (w1a2b), part of its title, or its app. Default: the current window. 'all' lists windows; 'screen' takes a picture of every monitor side by side; 'screen 2' of one monitor."},
        "image":{"type":"boolean","description":"Include a picture. Needed for anything visual: canvases, photos, games, layout."},
        "find":{"type":"string","description":"Only controls whose name or value contains this."},
        "region":{"type":"array","items":{"type":"number"},"description":"[x,y,width,height] in pixels of the last picture, to zoom in."}}}},
     {"name":"act","description":"Do one or more things in order, then get back what changed. Batch steps whenever you can predict them; that is much faster. Stops at the first step that fails.",
      "inputSchema":{"type":"object","required":["steps"],"properties":{
        "steps":{"type":"array","items":{"type":"object","required":["do"],"properties":{
          "do":{"type":"string","enum":["click","type","key","scroll","drag","hover","open","focus","window","wait","copy"]},
          "target":{"type":"string","description":"Control id such as e12. Preferred over x,y."},
          "x":{"type":"number","description":"Pixels in the last picture."},"y":{"type":"number"},
          "button":{"type":"string","enum":["left","right","middle"]},"count":{"type":"integer","description":"2 for a double-click."},
          "hold":{"type":"array","items":{"type":"string"},"description":"Keys held during a click or scroll, e.g. [\"ctrl\"]."},
          "real":{"type":"boolean","description":"Force a real mouse click, when a normal click had no effect."},
          "text":{"type":"string","description":"type: what to type. copy: text to put on the clipboard. wait: text to wait for."},
          "mode":{"type":"string","enum":["replace","insert"],"description":"type: replace the field's content, or insert at the cursor. Default: replace short fields, insert into long ones."},
          "enter":{"type":"boolean","description":"type: press Enter afterwards."},
          "keys":{"type":"string","description":"key: e.g. ctrl+s, alt+tab, or a sequence separated by spaces."},"times":{"type":"integer"},
          "amount":{"type":"integer","description":"scroll: wheel notches, positive is down (or right with sideways)."},"sideways":{"type":"boolean"},
          "path":{"type":"array","items":{"type":"array","items":{"type":"number"}},"description":"drag: [[x,y],[x,y],...] in the last picture. Use many points to draw a curve."},
          "to":{"type":"string","description":"drag: control id to drop on."},
          "open":{"type":"string","description":"open: app name, web address, file or folder."},
          "window":{"type":"string","description":"focus/window: which window."},
          "action":{"type":"string","enum":["maximize","minimize","restore","close","move"]},"bounds":{"type":"array","items":{"type":"number"},"description":"move: [x,y,width,height] in real screen pixels."},
          "gone":{"type":"boolean","description":"wait: until the text disappears instead."},"seconds":{"type":"number","description":"wait: how long, at most 30."}}}},
        "risk":{"$ref":"#/$defs/risk"},
        "view":{"type":"string","enum":["changes","image","none"],"description":"What to return. Default changes."}},
       "$defs":{"risk":{"type":"object","required":["will","could"],"description":"Required when anything here is hard to undo or affects others: sending, publishing, paying, deleting, installing, signing out, changing system settings, agreeing to terms.","properties":{"will":{"type":"string","description":"Plainly, what will happen, with specifics."},"could":{"type":"string","description":"Plainly, what could go wrong or be affected."}}}}}},
     {"name":"shell","description":"Run a Windows PowerShell 5.1 command. Best for files in bulk, system information, settings and anything with no good interface.",
      "inputSchema":{"type":"object","required":["command"],"properties":{"command":{"type":"string"},"folder":{"type":"string"},"seconds":{"type":"integer","description":"Time limit, default 60, at most 900."},
        "risk":{"type":"object","required":["will","could"],"description":"Required unless the command only reads.","properties":{"will":{"type":"string"},"could":{"type":"string"}}}}}},
     {"name":"file","description":"Read or change files. Overwritten files are backed up; recycle uses the Recycle Bin.",
      "inputSchema":{"type":"object","required":["op","path"],"properties":{"op":{"type":"string","enum":["read","list","write","append","replace","copy","move","mkdir","recycle"]},"path":{"type":"string"},"to":{"type":"string"},"text":{"type":"string"},"find":{"type":"string","description":"replace: exact text to replace."},"from":{"type":"integer","description":"read: first line."},"lines":{"type":"integer"},
        "risk":{"type":"object","required":["will","could"],"description":"Required when overwriting or recycling.","properties":{"will":{"type":"string"},"could":{"type":"string"}}}}}},
     {"name":"annotate","description":"Draw on top of the screen to show the user something. Stays until cleared. Shapes take a control id or picture coordinates.",
      "inputSchema":{"type":"object","properties":{"clear":{"type":"boolean","description":"Remove earlier drawings first."},
        "marks":{"type":"array","items":{"type":"object","required":["kind"],"properties":{"kind":{"type":"string","enum":["circle","box","arrow","note","highlight"]},"target":{"type":"string"},"x":{"type":"number"},"y":{"type":"number"},"w":{"type":"number"},"h":{"type":"number"},"to_x":{"type":"number"},"to_y":{"type":"number"},"text":{"type":"string"},"color":{"type":"string","description":"Name or #rrggbb."}}}},
        "style":{"type":"object","description":"Restyle FreeFall's reply text when the user asks.","properties":{"text":{"type":"string"},"background":{"type":"string"},"size":{"type":"number"}}}}}},
     {"name":"watch","description":"Wait for something without using any allowance: FreeFall checks locally, then messages you. After setting a watch, tell the user briefly and end your turn.",
      "inputSchema":{"type":"object","required":["for","then"],"properties":{"for":{"type":"string","enum":["text","text_gone","change","window","window_closed","file","app_closed","time"]},"value":{"type":"string","description":"The text, window title, file path, app name, or time as HH:mm. Not needed for change."},"window":{"type":"string","description":"text and change: which window. Default: the current one."},"minutes":{"type":"number","description":"Give up after this long. For time without value: how long to wait. Default 60, at most 720."},"every":{"type":"number","description":"Seconds between checks, default 3."},"repeat":{"type":"boolean","description":"Keep watching after it happens."},"then":{"type":"string","description":"What you should do when it happens."}}}},
     {"name":"remember","description":"Keep or drop a short fact between sessions, only when the user asks or states a lasting preference.",
      "inputSchema":{"type":"object","properties":{"fact":{"type":"string"},"forget":{"type":"string","description":"Drop facts containing this."}}}},
     {"name":"to_terminal","description":"Put a prompt into the user's Claude Code prompt box, for coding work better done there. They review and send it.",
      "inputSchema":{"type":"object","required":["prompt"],"properties":{"prompt":{"type":"string"}}}}
    ]
    """;

    public async Task<ToolReply> Call(string name, JsonElement a, CancellationToken ct)
    {
        if (session.TakeInterjection() is { } said) return new($"NOTHING WAS DONE. The user just said: \"{said}\". Follow that now.");
        try
        {
            return name switch
            {
                "look" => await Look(a, ct),
                "act" => await Act(a, ct),
                "shell" => await RunShell(a, ct),
                "file" => await File(a, ct),
                "annotate" => Annotate(a),
                "watch" => SetWatch(a),
                "remember" => Remember(a),
                "to_terminal" => Handoff(a),
                _ => new($"There is no tool {name}.", IsError: true)
            };
        }
        catch (ToolError e) { ActionLog.Write("error", new { name, e.Message }); return new(e.Message, IsError: true); }
    }

    static string? Str(JsonElement a, string k) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : v.GetRawText() : null;
    static double? Num(JsonElement a, string k) => a.TryGetProperty(k, out var v) ? v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.TryParse(v.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null : null;
    static bool Flag(JsonElement a, string k) => a.TryGetProperty(k, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && v.GetString() == "true"));
    static double[] Nums(JsonElement a, string k) => a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array ? [.. v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetDouble())] : [];

    // ---- looking ----------------------------------------------------------------------------

    /// <summary>The window being worked in: the last one used if it is still there, else the front one.</summary>
    WinInfo Current()
    {
        if (_target != 0 && Screen.Info(_target) is { Minimized: false } t && Native.IsWindowVisible(_target)) return t;
        var front = Screen.Windows().FirstOrDefault(w => !w.Minimized && !screen.IsHidden(w.Process)) ?? throw new ToolError("No window is open. Use act with do:open to open something.");
        _target = front.Handle;
        return front;
    }

    /// <summary>At the start of each request, begin from the window the user is in.</summary>
    public void FollowUser()
    {
        var front = Screen.Windows().FirstOrDefault(w => !w.Minimized && !screen.IsHidden(w.Process));
        if (front is not null) _target = front.Handle;
    }

    WinInfo FindWindow(string q)
    {
        var all = Screen.Windows();
        q = q.Trim();
        var hit = all.FirstOrDefault(w => $"w{w.Handle:x}" == q)
            ?? all.FirstOrDefault(w => w.Title.Equals(q, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(w => w.Title.Contains(q, StringComparison.OrdinalIgnoreCase))
            ?? all.FirstOrDefault(w => w.Process.Contains(q, StringComparison.OrdinalIgnoreCase));
        if (hit is null) throw new ToolError($"No window matches \"{q}\". Open windows:\n{ListWindows(all)}");
        if (screen.IsHidden(hit.Process)) throw new ToolError($"{hit.Process} is on the user's hidden apps list, so FreeFall can't look at or use it.");
        return hit;
    }

    string ListWindows(IEnumerable<WinInfo> all) =>
        string.Join('\n', all.Take(40).Select(w => screen.IsHidden(w.Process) ? "(a hidden app)" : w.Label).Distinct());

    async Task<ToolReply> Look(JsonElement a, CancellationToken ct)
    {
        var which = Str(a, "window");
        if (Nums(a, "region") is { Length: 4 } r)
        {
            var s = _lastShot ?? throw new ToolError("Take a picture first, then zoom into part of it.");
            var p = s.ToScreen(r[0], r[1]);
            var area = new RECT(p.X, p.Y, p.X + (int)(r[2] / s.Scale), p.Y + (int)(r[3] / s.Scale)).Intersect(s.Area);
            if (area.IsEmpty) throw new ToolError("That region is outside the picture.");
            var shot = _shotWindow != 0 && Native.IsWindow(_shotWindow) ? screen.CaptureWindow(_shotWindow, area) : screen.CaptureArea(area);
            return Pictured($"Zoomed in.", shot, _shotWindow);
        }
        if (which == "all") return new(ListWindows(Screen.Windows()) is { Length: > 0 } l ? l : "No windows are open.");
        if (which?.StartsWith("screen") == true)
        {
            var mons = Screen.Monitors();
            RECT area;
            if (int.TryParse(which[6..].Trim(), out var n)) area = (mons.FirstOrDefault(m => m.Index == n) ?? throw new ToolError($"There are {mons.Count} monitors.")).Bounds;
            else area = new(mons.Min(m => m.Bounds.Left), mons.Min(m => m.Bounds.Top), mons.Max(m => m.Bounds.Right), mons.Max(m => m.Bounds.Bottom));
            return Pictured($"{mons.Count} monitor{(mons.Count == 1 ? "" : "s")}. Windows, front to back:\n{ListWindows(Screen.Windows())}", screen.CaptureArea(area), 0);
        }
        if (which is not null) _target = FindWindow(which).Handle;
        var win = Current();
        await Task.CompletedTask;
        ct.ThrowIfCancellationRequested();
        return Describe(win, full: true, image: Flag(a, "image"), find: Str(a, "find"));
    }

    nint _shotWindow;
    ToolReply Pictured(string text, Shot shot, nint window)
    {
        _lastShot = shot; _shotWindow = window;
        if (window != 0 && Screen.Info(window) is { } w) { if (_shotAt.Count > 50) _shotAt.Clear(); _shotAt[shot.Id] = w.Rect; }
        return new($"{text}\n[picture {shot.Width}x{shot.Height}; x,y in later steps are pixels in it]", shot);
    }

    List<Snapshot> ReadAll(WinInfo win)
    {
        // Menus, dropdowns and dialogs are separate windows of the same app.
        var extra = Screen.Windows(untitled: true, undrawnOf: win.Pid)
            .Where(w => w.Pid == win.Pid && w.Handle != win.Handle && !w.Minimized && (Native.GetWindow(w.Handle, 4) == win.Handle || Native.Class(w.Handle) is "#32768" or "ComboLBox"))
            .Take(4);
        return [.. extra.Append(win).Select(w => uia.Read(w))];
    }

    /// <summary>The start-of-request view that goes along with what the user said.</summary>
    public (string Text, Shot? Image) Opening()
    {
        try
        {
            var r = Describe(Current(), full: true, image: false, find: null, max: 110);
            return ($"{r.Text}\nAll windows:\n{ListWindows(Screen.Windows())}", r.Image);
        }
        catch (ToolError e) { return (e.Message, null); }
    }

    ToolReply Describe(WinInfo win, bool full, bool image, string? find, int max = 260)
    {
        if (screen.IsHidden(win.Process)) throw new ToolError($"{win.Process} is on the user's hidden apps list.");
        var snaps = ReadAll(win);
        var text = new StringBuilder();
        foreach (var s in snaps)
        {
            var seen = _seen.TryGetValue(s.Window.Handle, out var old) ? old : null;
            var now = new Dictionary<int, string>();
            foreach (var n in s.Nodes.Where(n => !n.Offscreen)) now[n.Id] = n.Line;
            if (find is null) _seen[s.Window.Handle] = now;
            IEnumerable<string> lines;
            var note = "";
            if (find is not null)
            {
                lines = s.Nodes.Where(n => n.Name.Contains(find, StringComparison.OrdinalIgnoreCase) || n.Value.Contains(find, StringComparison.OrdinalIgnoreCase)).Select(n => n.Line);
                note = $" matching \"{find}\"";
            }
            else if (!full && seen is not null && Changes(seen, now) is { } diff) { lines = diff; note = diff.Count == 0 ? " unchanged" : " changes (+ new, ~ changed, - gone)"; }
            else
            {
                lines = s.Nodes.Where(n => !n.Offscreen).Select(n => new string(' ', Math.Min(n.Depth / 3, 5)) + n.Line);
                var hidden = s.Nodes.Count(n => n.Offscreen && n.Interactive);
                if (hidden > 0) note = $" ({hidden} more controls are scrolled out of view)";
            }
            var list = lines.ToList();
            text.Append(s.Window.Handle == win.Handle ? "Window " : "Popup ").Append(s.Window.Label).Append(note).Append('\n');
            foreach (var l in list.Take(max)) text.Append(l).Append('\n');
            if (list.Count > max || s.Truncated) text.Append($"[{(s.Truncated ? "many" : (list.Count - max).ToString())} more; use look with find]\n");
            if (find is not null && list.Count == 0) text.Append("nothing found\n");
        }
        if (snaps.All(x => x.Nodes.Count == 0) && Native.IsBusy(win.Handle, 200))
            return new($"{text}{win.Process} is busy and not answering yet. Wait a moment, then look again.");
        // With few readable controls the model needs to see the window instead.
        var sparse = find is null && full && snaps.Sum(s => s.Interactive) < 6;
        if (!image && !sparse) return new(text.ToString().TrimEnd());
        try { return Pictured(text.ToString().TrimEnd(), screen.CaptureWindow(win.Handle), win.Handle); }
        catch (ToolError e) when (!image) { return new($"{text}(No picture: {e.Message})"); }
    }

    /// <summary>The lines that differ, or null when so much changed that a full reading is clearer.</summary>
    public static List<string>? Changes(Dictionary<int, string> before, Dictionary<int, string> after)
    {
        var list = new List<string>();
        foreach (var (id, line) in after)
            if (!before.TryGetValue(id, out var was)) list.Add("+ " + line);
            else if (was != line) list.Add("~ " + line);
        foreach (var (id, line) in before) if (!after.ContainsKey(id)) list.Add("- " + Text.Clip(line, 70));
        return list.Count > 12 && list.Count > after.Count * 0.6 ? null : list;
    }

    /// <summary>What a window looked like before acting, to tell when the action has taken effect.</summary>
    sealed record Before(nint Window, ulong Print, HashSet<nint> Open);
    static Before Mark(nint w) => new(w, Screen.Fingerprint(w), [.. Screen.Windows(untitled: true, undrawnOf: Native.Pid(w)).Select(x => x.Handle)]);
    static WinInfo? Fresh(Before b) => Screen.Windows(untitled: true, undrawnOf: Native.Pid(b.Window)).FirstOrDefault(x => !b.Open.Contains(x.Handle) && x.Rect.Width > 20 && x.Rect.Height > 20 && Native.Class(x.Handle) is not ("Static" or "tooltips_class32" or "SysShadow" or "IME"));

    /// <summary>
    /// Waits until the screen has reacted and gone still. An action that may open something gets a little
    /// longer to show its first sign; one that does nothing visible costs under half a second.
    /// </summary>
    static async Task Settle(nint window, CancellationToken ct, Before? before = null)
    {
        var start = Environment.TickCount64;
        long Since() => Environment.TickCount64 - start;
        ulong last = 0;
        var changed = before is null;
        await Task.Delay(50, ct);
        while (Since() < (before is null ? 1300 : 2500))
        {
            if (!Native.IsWindow(window) || !Native.IsWindowVisible(window)) { await Task.Delay(120, ct); return; }
            if (Native.IsBusy(window)) { last = 0; await Task.Delay(20, ct); continue; }
            var f = Screen.Fingerprint(window);
            if (before is not null && Fresh(before) is { } fresh)
            {
                // Something opened: wait for that to finish drawing instead.
                before = null; changed = true; window = fresh.Handle; last = 0; start = Environment.TickCount64 - 100;
                for (int i = 0; i < 20 && Native.IsCloaked(window); i++) await Task.Delay(20, ct);
                await Task.Delay(60, ct);
                continue;
            }
            if (before is not null && f != before.Print) changed = true;
            if (f == last && Since() > (changed ? before is null ? 110 : 260 : 450)) return;
            last = f;
            await Task.Delay(45, ct);
        }
    }

    // ---- approval ---------------------------------------------------------------------------

    async Task Gate(Risk? found, JsonElement args, string detail, string app, CancellationToken ct, string[]? also = null)
    {
        string? will = null, could = null;
        if (args.TryGetProperty("risk", out var r) && r.ValueKind == JsonValueKind.Object) { will = Str(r, "will"); could = Str(r, "could"); }
        if (found is null && will is null && settings.AskBefore != "every") return;
        found ??= will is null ? RiskRules.AnyChange : RiskRules.Declared;
        if (string.IsNullOrWhiteSpace(will) && found != RiskRules.AnyChange)
            throw new ToolError($"NOT DONE: this needs the user's approval ({found.Title}) Detail: {Text.Clip(detail, 200)}. Repeat the same call from this step with risk: {{will, could}}, written plainly for the user.");
        if (session.IsAllowed(found, app)) return;
        var d = await session.Ask(new(found, will ?? detail, could ?? "", detail, app, also ?? []), ct);
        ActionLog.Write("approval", new { found.Category, detail, d.Allowed, d.Note });
        if (!d.Allowed) throw new ToolError(d.Note is { Length: > 0 } note ? $"The user did not allow that and said: \"{note}\". Follow that instead." : "The user did not allow that. Do not try another way to get the same effect. Stop, and ask what they would like.");
    }

    // ---- acting -----------------------------------------------------------------------------

    async Task<ToolReply> Act(JsonElement a, CancellationToken ct)
    {
        if (!a.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array || steps.GetArrayLength() == 0) throw new ToolError("act needs steps.");
        var log = new List<string>();
        // One approval up front covers the kinds of risk it showed. Anything else found on the way asks again.
        var covered = new HashSet<string>();
        if (HasRisk(a) || settings.AskBefore == "every")
        {
            var ahead = steps.EnumerateArray().Select(Foresee).OfType<Risk>().DistinctBy(r => r.Category).ToList();
            var worst = ahead.OrderBy(r => r.Undoable).ThenBy(r => r.Repeatable).FirstOrDefault();
            await Gate(worst, a, string.Join("\n", steps.EnumerateArray().Select(Plain)), _target != 0 ? Current().Process : "Windows", ct, [.. ahead.Where(r => r != worst).Select(r => r.Could)]);
            foreach (var r in ahead) covered.Add(r.Category);
        }
        string? stopped = null;
        Before? before = null;
        int i = 0, total = steps.GetArrayLength();
        foreach (var s in steps.EnumerateArray())
        {
            i++;
            ct.ThrowIfCancellationRequested();
            if (i > 1 && session.PeekInterjection()) { stopped = $"Stopped before step {i}: the user just said \"{session.TakeInterjection()}\". Follow that now."; break; }
            try
            {
                session.Step(Plain(s));
                before = Str(s, "do") is "click" or "key" || Flag(s, "enter") ? Mark(Current().Handle) : null;
                ct.ThrowIfCancellationRequested();
                var said = await One(s, a, covered, ct);
                ActionLog.Write("act", s);
                log.Add($"{i}. {said}");
            }
            catch (ToolError e) { stopped = $"Step {i} of {total} failed: {e.Message}"; ActionLog.Write("failed", new { step = s, e.Message }); break; }
        }
        var view = Str(a, "view") ?? "changes";
        var head = string.Join('\n', log) + (stopped is null ? "" : (log.Count > 0 ? "\n" : "") + stopped);
        if (view == "none" && stopped is null) return new(head);
        WinInfo win;
        try
        {
            if (_target != 0) await Settle(_target, ct, before?.Window == _target ? before : null);
            FollowDialog();
            win = Current();
        }
        catch (ToolError e) { return new($"{head}\n{e.Message}", IsError: stopped is not null); }
        var after = Describe(win, full: !_seen.ContainsKey(win.Handle), image: view == "image", find: null, max: 200);
        return new($"{head}\n\n{after.Text}", after.Image, stopped is not null);
    }

    /// <summary>If the app opened a dialog or a new window, work in that.</summary>
    void FollowDialog()
    {
        var cur = Screen.Info(_target);
        if (cur is null || !Native.IsWindowVisible(_target)) { _target = 0; return; }
        var dialog = Screen.Windows(undrawnOf: cur.Pid).FirstOrDefault(w => w.Pid == cur.Pid && w.Handle != _target && !w.Minimized && Native.GetWindow(w.Handle, 4) == _target);
        if (dialog is not null) _target = dialog.Handle;
    }

    /// <summary>One step in words, for the bar and the approval card.</summary>
    string Plain(JsonElement s)
    {
        string On() => Str(s, "target") is { } t ? NameOf(t) : Num(s, "x") is { } x ? $"at {x:0}, {Num(s, "y"):0}" : "";
        return (Str(s, "do") switch
        {
            "click" => $"{(Str(s, "button") == "right" ? "Right-click" : Num(s, "count") >= 2 ? "Double-click" : "Click")} {On()}",
            "type" => $"Type \"{Text.Clip(Str(s, "text") ?? "", 60)}\" {(Str(s, "target") is null ? "" : "in " + On())}{(Flag(s, "enter") ? " and press Enter" : "")}",
            "key" => $"Press {Str(s, "keys")}", "scroll" => Num(s, "amount") < 0 ? "Scroll up" : "Scroll down", "drag" => "Drag", "hover" => $"Point {On()}",
            "open" => $"Open {Str(s, "open")}", "focus" => $"Switch to {Str(s, "window")}", "window" => $"{Str(s, "action")} window",
            "wait" => Str(s, "text") is { } w ? $"Wait for \"{Text.Clip(w, 40)}\"" : "Wait", "copy" => "Put text on the clipboard", var d => d ?? "?"
        }).Trim();
    }

    string NameOf(string id)
    {
        try { var n = uia.Find(id); return n.Name.Length > 0 ? $"\"{Text.Clip(n.Name, 50)}\"" : n.Type; } catch (ToolError) { return id; }
    }

    POINT PointOf(JsonElement s) => PointAt(Num(s, "x") ?? throw new ToolError("Give a target id, or x and y."), Num(s, "y") ?? throw new ToolError("Give both x and y."));
    POINT PointAt(double x, double y)
    {
        var shot = _lastShot ?? throw new ToolError("x and y refer to a picture. Look with image:true first, or use a target id.");
        if (x < 0 || y < 0 || x > shot.Width || y > shot.Height) throw new ToolError($"{x:0},{y:0} is outside the last picture ({shot.Width}x{shot.Height}).");
        var p = shot.ToScreen(x, y);
        // The window may have moved since the picture was taken.
        if (_shotWindow != 0 && Screen.Info(_shotWindow) is { } w && _shotAt.TryGetValue(shot.Id, out var at)) { p.X += w.Rect.Left - at.Left; p.Y += w.Rect.Top - at.Top; }
        return p;
    }
    readonly Dictionary<string, RECT> _shotAt = [];

    static string[] Hold(JsonElement s) => s.TryGetProperty("hold", out var h) && h.ValueKind == JsonValueKind.Array ? [.. h.EnumerateArray().Select(x => x.GetString() ?? "")] : [];

    bool HasDraft(nint w)
    {
        if (!Native.IsWindow(w) || Screen.Info(w) is not { } info) return false;
        return uia.Read(info).Nodes.Any(n => n.Kind is 50004 or 50030 && n.Enabled && !n.State.Contains("read-only") && n.Value.Length > 0 && !n.Value.StartsWith("http") && !Regex.IsMatch(n.Name, "address|search|url|filter|find", RegexOptions.IgnoreCase));
    }

    string DialogText(nint w)
    {
        if (Screen.Info(w) is not { } info) return "";
        if (Native.Class(w) != "#32770" && (info.Rect.Width > 900 || info.Rect.Height > 600)) return "";
        return Text.Clip(info.Title + " " + string.Join(' ', uia.Read(info, 80).Nodes.Where(n => n.Type is "text" or "document" or "textbox").Select(n => n.Name + " " + n.Value)), 1500);
    }

    async Task<string> One(JsonElement s, JsonElement call, HashSet<string> covered, CancellationToken ct)
    {
        Task Check(Risk? r, string detail, string app) => r is null || covered.Contains(r.Category) ? Task.CompletedTask : Gate(r, call, detail, app, ct);
        switch (Str(s, "do"))
        {
            case "click":
            {
                var count = (int)(Num(s, "count") ?? 1);
                var button = Str(s, "button") ?? "left";
                var hold = Hold(s);
                if (Str(s, "target") is { } id)
                {
                    var n = uia.Refresh(uia.Find(id));
                    if (n.Offscreen) { uia.ScrollIntoView(n); await Task.Delay(120, ct); n = uia.Refresh(n); }
                    if (!n.Enabled) throw new ToolError($"\"{Text.Clip(n.Name, 60)}\" is disabled right now.");
                    var win = Screen.Info(n.Window) ?? throw new ToolError("That window has closed.");
                    Refuse(win);
                    if (button == "left") await Check(RiskRules.Click(n.Name, n.Type, win.Process, win.Title, HasDraftFor(n), DialogText(n.Window)), $"Click \"{n.Name}\" in {win.Title}", win.Process);
                    _target = n.Window;
                    session.Pulse(n.Rect);
                    if (settings.KeepPointerFree && button == "left" && count == 1 && hold.Length == 0 && !Flag(s, "real"))
                    {
                        if (n.Editable && n.Kind != 50003) { await Raise(n.Window, ct); uia.Focus(n); return $"Focused {Label(n)}."; }
                        ct.ThrowIfCancellationRequested();
                        if (uia.Activate(n) is { } how) return $"{Label(n)} {how}.";
                    }
                    if (n.Rect.IsEmpty) throw new ToolError($"{Label(n)} has no visible position, so it can't be clicked.");
                    await Raise(n.Window, ct);
                    n = uia.Refresh(n);
                    await Clear(n.Window, Mid(n.Rect));
                    await Pointer(() => input.Click(Mid(n.Rect).X, Mid(n.Rect).Y, button, count, hold, ct), Mid(n.Rect));
                    return $"Clicked {Label(n)}.";
                }
                var p = PointOf(s);
                if (_shotWindow != 0) { await Raise(_shotWindow, ct); _target = _shotWindow; }
                if (_shotWindow != 0) await Clear(_shotWindow, p);
                var (under, app, title) = await Under(p);
                if (button == "left")
                    foreach (var u in under)
                        if (RiskRules.Click(u.Name, u.Type, app, title, false, "") is { } r) { await Check(r, $"Click \"{u.Name}\" in {title}", app); break; }
                session.Pulse(new(p.X - 12, p.Y - 12, p.X + 12, p.Y + 12));
                await Pointer(() => input.Click(p.X, p.Y, button, count, hold, ct), p);
                return $"Clicked at {Num(s, "x"):0},{Num(s, "y"):0}{(under.FirstOrDefault(u => u.Name.Length > 0) is { } on ? $" on {on.Type} \"{Text.Clip(on.Name, 50)}\"" : "")}.";
            }
            case "type": return await TypeStep(s, call, Check, ct);
            case "key":
            {
                var keys = Str(s, "keys") ?? throw new ToolError("key needs keys.");
                foreach (var k in keys.Split(' ', StringSplitOptions.RemoveEmptyEntries)) Keys.Parse(k);
                var win = Current(); Refuse(win);
                await Raise(win.Handle, ct);
                var focused = uia.Focused();
                foreach (var k in keys.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    if (RiskRules.Key(k, win.Process, win.Title, focused, _typed.GetValueOrDefault(win.Handle, "")) is { } r) { await Check(r, $"Press {k} in {win.Title}{(_typed.GetValueOrDefault(win.Handle) is { Length: > 0 } t ? $"\n{t}" : "")}", win.Process); await Raise(win.Handle, ct); break; }
                await input.Press(keys, (int)(Num(s, "times") ?? 1), ct);
                if (keys.Contains("enter", StringComparison.OrdinalIgnoreCase)) _typed.Remove(win.Handle);
                if (Regex.IsMatch(keys, @"\b(win|alt\+tab|alt\+esc)\b", RegexOptions.IgnoreCase)) { await Task.Delay(350, ct); FollowUser(); }
                return $"Pressed {keys}.";
            }
            case "scroll":
            {
                var amount = (int)(Num(s, "amount") ?? 5);
                var side = Flag(s, "sideways");
                if (Str(s, "target") is { } id)
                {
                    var n = uia.Refresh(uia.Find(id));
                    if (settings.KeepPointerFree && Hold(s).Length == 0 && uia.Scroll(n, -amount, side)) return "Scrolled.";
                    await Raise(n.Window, ct);
                    await Pointer(() => input.Scroll(Mid(n.Rect).X, Mid(n.Rect).Y, side ? amount : -amount, side, Hold(s), ct), Mid(n.Rect));
                    return "Scrolled.";
                }
                var win = Current(); Refuse(win);
                if (Num(s, "x") is null && settings.KeepPointerFree && Hold(s).Length == 0)
                    if (uia.Read(win).Nodes.Where(n => n.Kind is 50030 or 50008 or 50028 or 50023 or 50033 or 50026 or 50025 or 50007).OrderByDescending(n => (long)n.Rect.Width * n.Rect.Height).Take(3).Any(n => uia.Scroll(n, -amount, side))) return "Scrolled.";
                var p = Num(s, "x") is null ? Mid(win.Rect) : PointOf(s);
                await Raise(win.Handle, ct);
                await Pointer(() => input.Scroll(p.X, p.Y, side ? amount : -amount, side, Hold(s), ct), p);
                return "Scrolled.";
            }
            case "hover":
            {
                var n = Str(s, "target") is { } id ? uia.Refresh(uia.Find(id)) : null;
                var p = n is null ? PointOf(s) : Mid(n.Rect);
                if (n is not null) await Raise(n.Window, ct);
                await Pointer(() => input.Hover(p.X, p.Y, ct), p);
                await Task.Delay(400, ct);
                return "Pointing there.";
            }
            case "drag":
            {
                var path = new List<POINT>();
                if (Str(s, "target") is { } from) path.Add(Mid(uia.Refresh(uia.Find(from)).Rect));
                if (s.TryGetProperty("path", out var pts) && pts.ValueKind == JsonValueKind.Array)
                    foreach (var q in pts.EnumerateArray()) if (q.ValueKind == JsonValueKind.Array && q.GetArrayLength() == 2) path.Add(PointAt(q[0].GetDouble(), q[1].GetDouble()));
                if (Str(s, "to") is { } to) path.Add(Mid(uia.Refresh(uia.Find(to)).Rect));
                if (path.Count < 2) throw new ToolError("drag needs a start and an end: a path with two or more points, or target and to.");
                var win = _shotWindow != 0 && Str(s, "target") is null ? _shotWindow : Current().Handle;
                await Raise(win, ct);
                await Pointer(() => input.Drag(path, ct), path[0]);
                return "Dragged.";
            }
            case "open":
            {
                var what = Str(s, "open") ?? Str(s, "text") ?? throw new ToolError("open needs something to open.");
                await Check(RiskRules.Open(what), $"Open {what}", "Windows");
                var before = Screen.Windows().ToDictionary(w => w.Handle, w => w.Title);
                var front = Native.GetForegroundWindow();
                var opened = Apps.Open(what);
                var end = Environment.TickCount64 + 8000;
                while (Environment.TickCount64 < end)
                {
                    await Task.Delay(100, ct);
                    var now = Screen.Windows();
                    var fresh = now.FirstOrDefault(w => !before.ContainsKey(w.Handle) && !w.Minimized && !w.Rect.IsEmpty)
                        ?? now.FirstOrDefault(w => w.Active && w.Handle != front)
                        ?? (Environment.TickCount64 > end - 6500 ? now.FirstOrDefault(w => w.Active && before.TryGetValue(w.Handle, out var t) && t != w.Title) : null);
                    if (fresh is null) continue;
                    _target = fresh.Handle;
                    await Ready(fresh.Handle, ct);
                    return $"Opened {opened}: {(Screen.Info(fresh.Handle) ?? fresh).Label}.";
                }
                return $"Asked Windows to open {opened}, but no new window appeared yet.";
            }
            case "focus":
            {
                var win = FindWindow(Str(s, "window") ?? Str(s, "target") ?? throw new ToolError("focus needs a window."));
                _target = win.Handle;
                await Raise(win.Handle, ct);
                return $"Switched to {Text.Clip(win.Title, 60)}.";
            }
            case "window":
            {
                var win = Str(s, "window") is { } q ? FindWindow(q) : Current();
                Refuse(win);
                switch (Str(s, "action"))
                {
                    case "maximize": Native.ShowWindow(win.Handle, 3); break;
                    case "minimize": Native.ShowWindow(win.Handle, 6); if (_target == win.Handle) _target = 0; break;
                    case "restore": Native.ShowWindow(win.Handle, 9); break;
                    case "close": Native.PostMessageW(win.Handle, 0x10, 0, 0); await Task.Delay(300, ct); break;
                    case "move":
                        var b = Nums(s, "bounds");
                        if (b.Length != 4) throw new ToolError("move needs bounds [x,y,width,height].");
                        if (Native.IsIconic(win.Handle)) Native.ShowWindow(win.Handle, 9);
                        Native.SetWindowPos(win.Handle, 0, (int)b[0], (int)b[1], (int)b[2], (int)b[3], 0x14);
                        break;
                    default: throw new ToolError("window needs an action.");
                }
                return $"Window {Str(s, "action")}: {Text.Clip(win.Title, 60)}.";
            }
            case "wait":
            {
                var limit = Math.Clamp(Num(s, "seconds") ?? (Str(s, "text") is null ? 1 : 15), 0.05, 30);
                if (Str(s, "text") is not { } text) { await Task.Delay(TimeSpan.FromSeconds(limit), ct); return "Waited."; }
                var gone = Flag(s, "gone");
                var end = Environment.TickCount64 + limit * 1000;
                while (true)
                {
                    if (Contains(Current(), text) != gone) return gone ? $"\"{text}\" has gone." : $"\"{text}\" is there.";
                    if (Environment.TickCount64 > end) throw new ToolError($"\"{text}\" {(gone ? "was still there" : "did not appear")} after {limit:0} seconds.");
                    if (session.PeekInterjection()) throw new ToolError("The wait was cut short because the user spoke.");
                    await Task.Delay(150, ct);
                }
            }
            case "copy":
                await session.SetClipboard(Str(s, "text") ?? throw new ToolError("copy needs text."));
                return "Put it on the clipboard.";
            default: throw new ToolError($"Unknown step \"{Str(s, "do")}\".");
        }
    }

    /// <summary>What the rules will say about a step, as far as can be told before running it.</summary>
    Risk? Foresee(JsonElement s)
    {
        try
        {
            if (Str(s, "do") == "open") return RiskRules.Open(Str(s, "open") ?? "");
            if (Str(s, "do") != "click" || Str(s, "button") == "right" || Str(s, "target") is not { } id) return null;
            var n = uia.Find(id);
            return Screen.Info(n.Window) is { } w ? RiskRules.Click(n.Name, n.Type, w.Process, w.Title, HasDraftFor(n), DialogText(n.Window)) : null;
        }
        catch (ToolError) { return null; }
    }

    static bool HasRisk(JsonElement call) => call.TryGetProperty("risk", out var r) && r.ValueKind == JsonValueKind.Object;

    bool HasDraftFor(Node n) => Regex.IsMatch(n.Name, @"^(reply|comment|share|forward|invite|done|save and close|update)\b", RegexOptions.IgnoreCase) && HasDraft(n.Window);

    void Refuse(WinInfo w)
    {
        if (screen.IsHidden(w.Process)) throw new ToolError($"{w.Process} is on the user's hidden apps list, so FreeFall can't use it.");
        if (Native.IsElevated(w.Pid) && !Environment.IsPrivilegedProcess) throw new ToolError($"{w.Process} is running as administrator, and Windows blocks FreeFall from controlling it. Ask the user to do this part.");
    }

    async Task<string> TypeStep(JsonElement s, JsonElement call, Func<Risk?, string, string, Task> check, CancellationToken ct)
    {
        var text = Str(s, "text") ?? throw new ToolError("type needs text.");
        var enter = Flag(s, "enter");
        WinInfo win;
        Node? n = null;
        if (Str(s, "target") is { } id)
        {
            n = uia.Refresh(uia.Find(id));
            if (!n.Enabled) throw new ToolError($"{Label(n)} is disabled right now.");
            win = Screen.Info(n.Window) ?? throw new ToolError("That window has closed.");
            _target = n.Window;
        }
        else win = Current();
        Refuse(win);
        const string secret = "That is a password field. FreeFall never types passwords. Ask the user to fill it in, then carry on.";
        if (n?.Password == true) throw new ToolError(secret);
        var terminal = RiskRules.IsTerminal(win.Process);
        if (terminal && text.Contains('\n')) await check(RiskRules.Shell(text), $"Type and run in {win.Title}:\n{text}", win.Process);
        var done = false;
        var said = "";
        if (n is not null)
        {
            session.Pulse(n.Rect);
            var now = n.Kind == 50015 ? "" : uia.ReadText(n) ?? "";
            var mode = Str(s, "mode") ?? (n.Kind == 50030 || now.Length > 200 || now.Contains('\n') ? "insert" : "replace");
            if (n.Kind == 50015 || (settings.KeepPointerFree && mode == "replace" && !terminal)) done = uia.SetValue(n, text);
            if (n.Kind == 50015 && !done) throw new ToolError("That slider can't be set directly. Drag it instead.");
            if (!done)
            {
                await Raise(n.Window, ct);
                uia.Focus(n);
                await Task.Delay(40, ct);
                if (uia.Focused() is not { Focused: true } f || !f.Rect.Equals(n.Rect)) { var m = Mid(uia.Refresh(n).Rect); await Clear(n.Window, m); await Pointer(() => input.Click(m.X, m.Y, "left", 1, [], ct), m); }
                if (mode == "replace" && now.Length > 0) await input.Press("ctrl+a", 1, ct);
            }
            said = $" in {Label(n)}";
        }
        if (!done)
        {
            await Raise(win.Handle, ct);
            var f = uia.Focused();
            if (f?.Password == true) throw new ToolError(secret);
            var soft = RiskRules.IsChat(win.Process) || (f is not null && Regex.IsMatch(f.Name, "message|comment|reply|chat", RegexOptions.IgnoreCase));
            await input.Type(text, soft, ct);
        }
        _typed[win.Handle] = (n is null ? _typed.GetValueOrDefault(win.Handle, "") : "") + text;
        if (enter)
        {
            await Raise(win.Handle, ct);
            if (n is not null && done) uia.Focus(n);
            var typed = _typed[win.Handle];
            if (RiskRules.Key("enter", win.Process, win.Title, uia.Focused(), typed) is { } r) { await check(r, $"Press Enter in {win.Title}\n{typed}", win.Process); await Raise(win.Handle, ct); }
            await input.Press("enter", 1, ct);
            _typed.Remove(win.Handle);
        }
        return $"Typed {text.Length} characters{said}{(enter ? " and pressed Enter" : "")}.";
    }

    static string Label(Node n) => $"{n.Type} \"{Text.Clip(n.Name.Length > 0 ? n.Name : "e" + n.Id, 50)}\"";
    static POINT Mid(RECT r) => new((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);

    /// <summary>Makes sure the mouse would land in the intended app, not in something lying on top of it.</summary>
    async Task Clear(nint window, POINT p)
    {
        await session.StepAside(true);
        try
        {
            var top = Native.GetAncestor(Native.WindowFromPoint(p), 2);
            if (top == 0 || Native.Pid(top) == Native.Pid(window)) return;
            var over = Screen.Info(top);
            throw new ToolError($"{(over is null || screen.IsHidden(over.Process) ? "Another window" : $"\"{Text.Clip(over.Title.Length > 0 ? over.Title : over.Process, 50)}\"")} is covering that spot, so nothing was clicked. Move or minimize it, or tell the user.");
        }
        finally { await session.StepAside(false); }
    }

    async Task<(List<Node> Nodes, string App, string Title)> Under(POINT p)
    {
        await session.StepAside(true);
        try
        {
            var h = Native.GetAncestor(Native.WindowFromPoint(p), 2);
            var info = Screen.Info(h);
            if (info is not null) Refuse(info);
            var list = new List<Node>();
            if (uia.At(p) is { } n) { list.Add(n); if (uia.Above(n) is { } up) { list.Add(up); if (uia.Above(up) is { } up2 && up2.Rect.Width < 500) list.Add(up2); } }
            return (list, info?.Process ?? "", info?.Title ?? "");
        }
        finally { await session.StepAside(false); }
    }

    /// <summary>Runs a pointer action with FreeFall's own bar out of the way.</summary>
    async Task Pointer(Func<Task> act, POINT at)
    {
        await session.StepAside(true);
        try { await act(); } finally { await session.StepAside(false); }
    }

    async Task Raise(nint h, CancellationToken ct)
    {
        if (!Native.IsWindow(h)) throw new ToolError("That window has closed.");
        if (Native.GetForegroundWindow() == h && !Native.IsIconic(h)) return;
        await input.WaitForQuiet(ct);
        if (Native.IsIconic(h)) Native.ShowWindow(h, 9);
        for (int i = 0; i < 3; i++)
        {
            var mine = Native.GetCurrentThreadId();
            var front = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out _);
            if (front != 0 && front != mine) Native.AttachThreadInput(mine, front, true);
            try { Native.BringWindowToTop(h); Native.SetForegroundWindow(h); }
            finally { if (front != 0 && front != mine) Native.AttachThreadInput(mine, front, false); }
            for (int k = 0; k < 8; k++)
            {
                if (Native.GetForegroundWindow() == h || Native.GetAncestor(Native.GetForegroundWindow(), 3) == h) return;
                await Task.Delay(25, ct);
            }
        }
        throw new ToolError("Windows would not bring that window to the front. Ask the user to click it.");
    }

    async Task Ready(nint h, CancellationToken ct)
    {
        for (int i = 0; i < 25; i++)
        {
            if (Screen.Info(h) is { } w && uia.Read(w, 60).Interactive >= 2) break;
            await Task.Delay(120, ct);
        }
        await Settle(h, ct);
    }

    bool Contains(WinInfo w, string text) => ReadAll(w).Any(s => s.Nodes.Any(n => !n.Offscreen && (n.Name.Contains(text, StringComparison.OrdinalIgnoreCase) || n.Value.Contains(text, StringComparison.OrdinalIgnoreCase))) || s.Window.Title.Contains(text, StringComparison.OrdinalIgnoreCase));

    // ---- everything else --------------------------------------------------------------------

    async Task<ToolReply> RunShell(JsonElement a, CancellationToken ct)
    {
        var cmd = Str(a, "command") ?? throw new ToolError("shell needs a command.");
        session.Step("Run " + Text.Clip(cmd, 80));
        await Gate(RiskRules.Shell(cmd), a, cmd, "PowerShell", ct);
        ActionLog.Write("shell", cmd);
        return new(await Shell.Run(cmd, Str(a, "folder") is { } f ? Files.Full(f) : null, (int)(Num(a, "seconds") ?? 60), ct));
    }

    async Task<ToolReply> File(JsonElement a, CancellationToken ct)
    {
        var op = Str(a, "op") ?? throw new ToolError("file needs op.");
        var path = Files.Full(Str(a, "path") ?? "");
        var to = Str(a, "to") is { } t ? Files.Full(t) : null;
        if (to is not null && op is "copy" or "move") to = Files.Destination(path, to!);
        session.Step($"{char.ToUpper(op[0])}{op[1..]} {System.IO.Path.GetFileName(path)}");
        var text = Str(a, "text");
        var changes = op is not ("read" or "list");
        if (changes || Files.Judge(op, path, to) is not null)
            await Gate(Files.Judge(op, path, to), a, $"{op} {path}{(to is null ? "" : " to " + to)}{(text is null ? "" : "\n" + Text.ClipBlock(text, 1200))}", "Files", ct);
        ActionLog.Write("file", new { op, path, to });
        return new(await Task.Run(() => Files.Do(op, path, to, text, Str(a, "find"), (int)(Num(a, "from") ?? 1), (int)(Num(a, "lines") ?? 0)), ct));
    }

    ToolReply Annotate(JsonElement a)
    {
        var marks = new List<Mark>();
        if (a.TryGetProperty("marks", out var ms) && ms.ValueKind == JsonValueKind.Array)
            foreach (var m in ms.EnumerateArray())
            {
                RECT area;
                if (Str(m, "target") is { } id)
                {
                    var n = uia.Refresh(uia.Find(id));
                    if (n.Offscreen) { uia.ScrollIntoView(n); Thread.Sleep(150); n = uia.Refresh(n); }
                    if (n.Rect.IsEmpty) throw new ToolError($"{Label(n)} is not visible, so it can't be pointed at.");
                    area = n.Rect;
                }
                else
                {
                    var p = PointOf(m);
                    var k = _lastShot!.Scale;
                    area = new(p.X, p.Y, p.X + (int)((Num(m, "w") ?? 0) / k), p.Y + (int)((Num(m, "h") ?? 0) / k));
                }
                var to = Num(m, "to_x") is { } tx && Num(m, "to_y") is { } ty ? PointAt(tx, ty) : Mid(area);
                marks.Add(new(Str(m, "kind") ?? "circle", area, to, Str(m, "text") ?? "", Str(m, "color") ?? ""));
            }
        if (a.TryGetProperty("style", out var st) && st.ValueKind == JsonValueKind.Object) session.Restyle(Str(st, "text"), Str(st, "background"), Num(st, "size"));
        ActionLog.Write("draw", new { clear = Flag(a, "clear"), marks = marks.Select(m => $"{m.Kind} {m.Text}".Trim()) });
        session.Draw(Flag(a, "clear"), marks);
        return new(marks.Count > 0 ? "Drawn." : "Done.");
    }

    ToolReply SetWatch(JsonElement a)
    {
        var kind = Str(a, "for") ?? throw new ToolError("watch needs for.");
        var value = Str(a, "value") ?? "";
        var then = Str(a, "then") ?? throw new ToolError("watch needs then.");
        if (value.Length == 0 && kind is not ("change" or "time")) throw new ToolError($"watch for {kind} needs a value.");
        var win = kind is "text" or "text_gone" or "change" ? Str(a, "window") is { } q ? FindWindow(q) : Current() : null;
        if (kind == "app_closed" && !AppRunning(value)) throw new ToolError($"{value} is not running.");
        var minutes = Math.Clamp(Num(a, "minutes") ?? 60, 0.05, 720);
        DateTime? at = null;
        if (kind == "time")
        {
            if (value.Length > 0)
            {
                if (!TimeOnly.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var tm)) throw new ToolError("Give the time as HH:mm.");
                at = DateTime.Today + tm.ToTimeSpan(); if (at <= DateTime.Now) at = at.Value.AddDays(1);
            }
            else at = DateTime.Now.AddMinutes(minutes);
            minutes = 1500;
        }
        var path = kind == "file" ? Files.Full(value) : value;
        var firstPrint = kind == "change" ? Screen.Fingerprint(win!.Handle) : 0;
        var seen = false;
        Func<string?> test = kind switch
        {
            "text" => () => !Native.IsWindow(win!.Handle) ? "The window closed." : Contains(win!, value) ? $"\"{value}\" appeared." : null,
            "text_gone" => () => !Native.IsWindow(win!.Handle) ? "The window closed." : !Contains(win!, value) ? $"\"{value}\" has gone." : null,
            "change" => () =>
            {
                if (!Native.IsWindow(win!.Handle)) return "The window closed.";
                var f = Screen.Fingerprint(win.Handle);
                if (f == firstPrint || f == 0) return null;
                firstPrint = f; return "The window changed.";
            },
            "window" => () => Screen.Windows().FirstOrDefault(w => w.Title.Contains(value, StringComparison.OrdinalIgnoreCase)) is { } w ? $"{w.Label} opened." : null,
            "window_closed" => () => { var here = Screen.Windows().Any(w => w.Title.Contains(value, StringComparison.OrdinalIgnoreCase)); seen |= here; return seen && !here ? $"The window \"{value}\" closed." : null; },
            "file" => () => System.IO.File.Exists(path) || System.IO.Directory.Exists(path) ? $"{path} exists." : null,
            "app_closed" => () => AppRunning(value) ? null : $"{value} closed.",
            "time" => () => DateTime.Now >= at ? $"It is {DateTime.Now:HH:mm}." : null,
            _ => throw new ToolError($"Can't watch for \"{kind}\".")
        };
        var label = kind switch { "time" => $"until {at:HH:mm}", "change" => $"changes in {Text.Clip(win!.Title, 30)}", "text" => $"for \"{Text.Clip(value, 30)}\"", "text_gone" => $"\"{Text.Clip(value, 30)}\" to go", "file" => $"for {System.IO.Path.GetFileName(path)}", _ => $"{value} ({kind.Replace('_', ' ')})" };
        session.Watches.Add(label, test, TimeSpan.FromSeconds(Math.Clamp(Num(a, "every") ?? 3, 0.5, 600)), TimeSpan.FromMinutes(minutes), Flag(a, "repeat") && kind != "time", then);
        return new($"Watching {label}. End your turn now; you will get a message when it happens.");

        static bool AppRunning(string name)
        {
            var n = name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
            var ps = System.Diagnostics.Process.GetProcessesByName(n);
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        }
    }

    static ToolReply Remember(JsonElement a)
    {
        if (Str(a, "forget") is { Length: > 0 } f) return new($"Dropped {Memory.Forget(f)}.");
        Memory.Add(Str(a, "fact") ?? throw new ToolError("remember needs a fact."));
        return new("Remembered.");
    }

    ToolReply Handoff(JsonElement a) => new(session.ToTerminal(Str(a, "prompt") ?? throw new ToolError("to_terminal needs a prompt."))
        ? "It is in the prompt box of their terminal, waiting for them to send it." : "No Claude Code terminal with FreeFall is connected.");
}
