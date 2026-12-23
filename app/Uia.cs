using System.Runtime.InteropServices;
using System.Text;
using Interop.UIAutomationClient;

namespace FreeFall;

/// <summary>One control on screen, with an id that stays the same while the control exists.</summary>
public sealed record Node(int Id, IUIAutomationElement Element, nint Window, int Kind, string Name, string Value, RECT Rect,
    bool Enabled, bool Offscreen, bool Password, bool Focused, string State, bool Interactive, int Depth)
{
    public string Type => Uia.KindName(Kind);
    public bool Editable => Kind is 50004 or 50030 or 50003;
    public string Line
    {
        get
        {
            var s = new StringBuilder().Append('e').Append(Id).Append(' ').Append(Type);
            if (Name.Length > 0) s.Append(" \"").Append(Text.Clip(Name, 140)).Append('"');
            if (Password) s.Append(" = (password, hidden)");
            else if (Value.Length > 0 && Value != Name) s.Append(" = \"").Append(Text.Clip(Value, 200)).Append('"');
            if (State.Length > 0) s.Append(' ').Append(State);
            if (!Enabled) s.Append(" disabled");
            if (Focused) s.Append(" focused");
            if (Offscreen) s.Append(" offscreen");
            return s.ToString();
        }
    }
}

public sealed record Snapshot(WinInfo Window, List<Node> Nodes, bool Truncated)
{
    public int Interactive => Nodes.Count(n => n.Interactive && !n.Offscreen);
}

/// <summary>Reads and operates app controls through Windows UI Automation, without the mouse.</summary>
public sealed class Uia
{
    const int RuntimeId = 30000, Rect = 30001, ControlType = 30003, NameId = 30005, HasFocus = 30008, Focusable = 30009, IsEnabled = 30010,
        HelpText = 30013, IsPassword = 30019, IsOffscreen = 30022, HasExpand = 30028, HasInvoke = 30031, HasSelectionItem = 30036, HasToggle = 30041, HasValue = 30043,
        ValueValue = 30045, ReadOnly = 30046, RangeValue = 30047, ExpandState = 30070, IsSelected = 30079, ToggleState = 30086;
    const int PInvoke = 10000, PValue = 10002, PRange = 10003, PScroll = 10004, PExpand = 10005, PSelectionItem = 10010, PText = 10014, PToggle = 10015, PScrollItem = 10017, PLegacy = 10018;

    readonly IUIAutomation _uia;
    readonly IUIAutomationCacheRequest _cache;
    readonly Dictionary<string, int> _ids = [];
    readonly Dictionary<int, Node> _nodes = [];
    readonly Lock _gate = new();
    int _next;

    public Uia()
    {
        // AutoSetFocus is turned off below: it would pull each window to the front, away from what you are doing.
        // Must be made on a multithreaded-apartment thread. Made on the window thread, every call would
        // be passed back to that thread and stall whenever it is busy.
        _uia = Task.Run(() => (IUIAutomation)new CUIAutomation8()).GetAwaiter().GetResult();
        if (_uia is IUIAutomation2 u2) { u2.ConnectionTimeout = 3000; u2.TransactionTimeout = 5000; u2.AutoSetFocus = 0; }
        _cache = _uia.CreateCacheRequest();
        foreach (var p in new[] { RuntimeId, Rect, ControlType, NameId, HasFocus, Focusable, IsEnabled, HelpText, IsPassword, IsOffscreen, HasExpand, HasInvoke,
                     HasSelectionItem, HasToggle, HasValue, ValueValue, ReadOnly, RangeValue, ExpandState, IsSelected, ToggleState }) _cache.AddProperty(p);
        _cache.TreeScope = TreeScope.TreeScope_Subtree;
        _cache.TreeFilter = _uia.ControlViewCondition;
    }

    public static string KindName(int k) => k switch
    {
        50000 => "button", 50001 => "calendar", 50002 => "checkbox", 50003 => "combobox", 50004 => "textbox", 50005 => "link", 50006 => "image", 50007 => "listitem",
        50008 => "list", 50009 => "menu", 50010 => "menubar", 50011 => "menuitem", 50012 => "progress", 50013 => "radio", 50014 => "scrollbar", 50015 => "slider",
        50016 => "spinner", 50017 => "statusbar", 50018 => "tabs", 50019 => "tab", 50020 => "text", 50021 => "toolbar", 50022 => "tooltip", 50023 => "tree", 50024 => "treeitem",
        50025 => "custom", 50026 => "group", 50027 => "thumb", 50028 => "grid", 50029 => "row", 50030 => "document", 50031 => "splitbutton", 50032 => "window", 50033 => "pane",
        50034 => "header", 50035 => "headeritem", 50036 => "table", 50037 => "titlebar", 50038 => "separator", _ => "element"
    };

    static bool IsControl(int k) => k is 50000 or 50002 or 50003 or 50004 or 50005 or 50007 or 50011 or 50013 or 50015 or 50016 or 50019 or 50024 or 50029 or 50030 or 50031 or 50035;

    static T Get<T>(IUIAutomationElement e, int prop, T fallback)
    {
        try { return e.GetCachedPropertyValue(prop) is T v ? v : fallback; }
        catch (Exception x) when (x is COMException or InvalidOperationException) { return fallback; }
    }

    public Snapshot Read(WinInfo window, int maxNodes = 1500)
    {
        IUIAutomationElement root;
        try { root = _uia.ElementFromHandleBuildCache(window.Handle, _cache); }
        catch (Exception e) when (e is COMException or TimeoutException or UnauthorizedAccessException)
        { return new(window, [], false); }
        if (root is null) return new(window, [], false);
        var nodes = new List<Node>();
        var truncated = false;
        // A window that has opened but not drawn yet calls all its controls off-screen.
        var undrawn = Native.IsCloaked(window.Handle);
        lock (_gate)
        {
            Walk(root, 0, "");
            if (_nodes.Count > 12000)
                foreach (var old in _nodes.Keys.Where(k => k < _next - 6000).ToList()) _nodes.Remove(old);
            if (_ids.Count > 12000)
                foreach (var old in _ids.Where(p => !_nodes.ContainsKey(p.Value)).Select(p => p.Key).ToList()) _ids.Remove(old);
        }
        return new(window, nodes, truncated);

        void Walk(IUIAutomationElement e, int depth, string parentName)
        {
            if (nodes.Count >= maxNodes) { truncated = true; return; }
            var kind = Get(e, ControlType, 0);
            var name = Get(e, NameId, "").Trim();
            if (name.Length == 0) name = Get(e, HelpText, "").Trim();
            var rect = Get<double[]?>(e, Rect, null) is { Length: 4 } d && !double.IsInfinity(d[0])
                ? new RECT((int)d[0], (int)d[1], (int)(d[0] + d[2]), (int)(d[1] + d[3])) : default;
            var off = (!undrawn && Get(e, IsOffscreen, false)) || rect.IsEmpty;
            var hasAction = Get(e, HasInvoke, false) || Get(e, HasToggle, false) || Get(e, HasSelectionItem, false);
            var password = Get(e, IsPassword, false);
            var value = password ? "" : Get(e, HasValue, false) ? Get(e, ValueValue, "").Trim() : kind is 50015 or 50012 or 50016 ? Get(e, RangeValue, 0.0).ToString("0.##") : "";
            var interactive = IsControl(kind) || hasAction;
            var keep = kind is not (50037 or 50014 or 50027 or 50038)
                && (interactive || (name.Length > 0 && name != parentName && kind is not (50033 or 50032)) || (kind == 50012));
            // The document that holds a whole page is only useful as a scroll target; its value is just the URL.
            if (depth > 0 && keep)
            {
                var id = IdOf(e);
                var state = new StringBuilder();
                if (Get(e, HasToggle, false)) state.Append(Get(e, ToggleState, 0) switch { 1 => "on", 2 => "mixed", _ => "off" });
                if (Get(e, HasSelectionItem, false) && Get(e, IsSelected, false)) state.Append(state.Length > 0 ? " selected" : "selected");
                if (Get(e, HasExpand, false)) { var x = Get(e, ExpandState, 3); if (x != 3) state.Append(state.Length > 0 ? " " : "").Append(x == 0 ? "collapsed" : "expanded"); }
                if (kind is 50004 or 50030 && Get(e, HasValue, false) && Get(e, ReadOnly, false) && kind == 50004) state.Append(state.Length > 0 ? " " : "").Append("read-only");
                var node = new Node(id, e, window.Handle, kind, name, value, rect, Get(e, IsEnabled, true), off, password, Get(e, HasFocus, false), state.ToString(), interactive, depth);
                nodes.Add(node);
                _nodes[id] = node;
            }
            if (kind == 50037) return; // the window's own title bar buttons
            IUIAutomationElementArray? kids;
            try { kids = e.GetCachedChildren(); } catch (Exception x) when (x is COMException or InvalidOperationException) { return; }
            if (kids is null) return;
            for (int i = 0, n = kids.Length; i < n; i++) Walk(kids.GetElement(i), depth + 1, name.Length > 0 ? name : parentName);
        }
    }

    int IdOf(IUIAutomationElement e)
    {
        var key = Get<int[]?>(e, RuntimeId, null) is { Length: > 0 } r ? string.Join('.', r) : null;
        if (key is not null && _ids.TryGetValue(key, out var id)) return id;
        id = ++_next;
        if (key is not null) _ids[key] = id;
        return id;
    }

    public Node Find(string id)
    {
        if (!int.TryParse(id.TrimStart('e', 'E'), out var n)) throw new ToolError($"\"{id}\" is not a control id. Use ids such as e12 from the latest screen reading.");
        lock (_gate) return _nodes.TryGetValue(n, out var node) ? node : throw new ToolError($"There is no control {id}. Look at the screen again.");
    }

    /// <summary>Reads the control afresh, so nothing acts on a position or state that has gone stale.</summary>
    public Node Refresh(Node n)
    {
        try
        {
            var e = n.Element;
            var r = e.CurrentBoundingRectangle;
            return n with
            {
                Rect = new RECT(r.left, r.top, r.right, r.bottom), Name = (e.CurrentName ?? "").Trim() is { Length: > 0 } s ? s : n.Name,
                Enabled = e.CurrentIsEnabled != 0, Offscreen = e.CurrentIsOffscreen != 0 && !Native.IsCloaked(n.Window), Password = e.CurrentIsPassword != 0
            };
        }
        catch (Exception x) when (x is COMException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        { throw new ToolError($"Control e{n.Id} ({n.Type} \"{Text.Clip(n.Name, 60)}\") is no longer there. Look at the screen again."); }
    }

    public Node? Focused()
    {
        try
        {
            var e = _uia.GetFocusedElement();
            return e is null ? null : Describe(e);
        }
        catch (Exception x) when (x is COMException or InvalidOperationException or TimeoutException) { return null; }
    }

    public Node? At(POINT p)
    {
        try
        {
            var e = _uia.ElementFromPoint(new tagPOINT { x = p.X, y = p.Y });
            return e is null ? null : Describe(e);
        }
        catch (Exception x) when (x is COMException or InvalidOperationException or TimeoutException) { return null; }
    }

    public Node? Above(Node n)
    {
        try { return _uia.ControlViewWalker.GetParentElement(n.Element) is { } p ? Describe(p) : null; }
        catch (Exception x) when (x is COMException or InvalidOperationException or TimeoutException) { return null; }
    }

    static Node Describe(IUIAutomationElement e)
    {
        var r = e.CurrentBoundingRectangle;
        string value = "";
        if (e.CurrentIsPassword == 0 && e.GetCurrentPattern(PValue) is IUIAutomationValuePattern v) value = v.CurrentValue ?? "";
        return new(0, e, 0, e.CurrentControlType, (e.CurrentName ?? "").Trim(), value, new(r.left, r.top, r.right, r.bottom),
            e.CurrentIsEnabled != 0, e.CurrentIsOffscreen != 0, e.CurrentIsPassword != 0, e.CurrentHasKeyboardFocus != 0, "", true, 0);
    }

    static T? Pattern<T>(IUIAutomationElement e, int id) where T : class
    {
        try { return e.GetCurrentPattern(id) as T; } catch (Exception x) when (x is COMException or InvalidOperationException) { return null; }
    }

    /// <summary>
    /// Activates a control the way a screen reader would. Returns how, or null when only a real click will do.
    /// </summary>
    public string? Activate(Node n)
    {
        var e = n.Element;
        if (n.Kind is 50004 or 50030 or 50015) return null;
        if (n.Kind == 50002 && Pattern<IUIAutomationTogglePattern>(e, PToggle) is { } toggle) return Run(toggle.Toggle, "toggled");
        if (n.Kind is 50013 or 50019 or 50007 or 50029 or 50024 && Pattern<IUIAutomationSelectionItemPattern>(e, PSelectionItem) is { } select) return Run(select.Select, "selected");
        if (Pattern<IUIAutomationExpandCollapsePattern>(e, PExpand) is { } expand && expand.CurrentExpandCollapseState is var s && s != ExpandCollapseState.ExpandCollapseState_LeafNode && n.Kind is 50003 or 50011 or 50031)
            return Run(s == ExpandCollapseState.ExpandCollapseState_Expanded ? expand!.Collapse : expand!.Expand, s == ExpandCollapseState.ExpandCollapseState_Expanded ? "collapsed" : "expanded");
        if (Pattern<IUIAutomationInvokePattern>(e, PInvoke) is { } invoke) return Run(invoke.Invoke, "pressed");
        if (Pattern<IUIAutomationTogglePattern>(e, PToggle) is { } t2) return Run(t2.Toggle, "toggled");
        return null;
    }

    public void ScrollIntoView(Node n)
    {
        try { Pattern<IUIAutomationScrollItemPattern>(n.Element, PScrollItem)?.ScrollIntoView(); } catch (COMException) { }
    }

    public bool SetValue(Node n, string text)
    {
        if (n.Kind == 50015 && double.TryParse(text, out var d) && Pattern<IUIAutomationRangeValuePattern>(n.Element, PRange) is { } range)
        {
            if (d < range.CurrentMinimum || d > range.CurrentMaximum) throw new ToolError($"The slider goes from {range.CurrentMinimum} to {range.CurrentMaximum}.");
            return Run(() => range.SetValue(d), "set") is not null;
        }
        if (Pattern<IUIAutomationValuePattern>(n.Element, PValue) is not { } v || v.CurrentIsReadOnly != 0) return false;
        if (Run(() => v.SetValue(text), "set") is null) return false;
        // Some editors accept the call and ignore it, so check.
        for (int i = 0; i < 6; i++)
        {
            try { if (Same(v.CurrentValue ?? "", text)) return true; } catch (COMException) { return false; }
            Thread.Sleep(30);
        }
        return false;
        static bool Same(string a, string b) => a.ReplaceLineEndings("\n").TrimEnd() == b.ReplaceLineEndings("\n").TrimEnd();
    }

    public string? ReadText(Node n)
    {
        if (n.Password) return null;
        if (Pattern<IUIAutomationTextPattern>(n.Element, PText) is { } t) try { return t.DocumentRange.GetText(20000); } catch (COMException) { }
        return Pattern<IUIAutomationValuePattern>(n.Element, PValue)?.CurrentValue;
    }

    public bool Scroll(Node n, int notches, bool horizontal)
    {
        // Walk up to whatever actually scrolls.
        var walker = _uia.ControlViewWalker;
        for (var e = n.Element; e is not null; e = Parent(e))
            if (Pattern<IUIAutomationScrollPattern>(e, PScroll) is { } s && (horizontal ? s.CurrentHorizontallyScrollable : s.CurrentVerticallyScrollable) != 0)
            {
                var step = notches > 0 == !horizontal ? ScrollAmount.ScrollAmount_SmallDecrement : ScrollAmount.ScrollAmount_SmallIncrement;
                var big = notches > 0 == !horizontal ? ScrollAmount.ScrollAmount_LargeDecrement : ScrollAmount.ScrollAmount_LargeIncrement;
                var count = Math.Abs(notches);
                return Run(() =>
                {
                    for (int i = 0; i < Math.Min(count / 5, 40); i++) s.Scroll(horizontal ? big : ScrollAmount.ScrollAmount_NoAmount, horizontal ? ScrollAmount.ScrollAmount_NoAmount : big);
                    for (int i = 0; i < count % 5; i++) s.Scroll(horizontal ? step : ScrollAmount.ScrollAmount_NoAmount, horizontal ? ScrollAmount.ScrollAmount_NoAmount : step);
                }, "scrolled") is not null;
            }
        return false;
        IUIAutomationElement? Parent(IUIAutomationElement e) { try { return walker.GetParentElement(e); } catch (COMException) { return null; } }
    }

    public void Focus(Node n) { try { n.Element.SetFocus(); } catch (Exception x) when (x is COMException or InvalidOperationException) { } }

    /// <summary>
    /// Runs a control call off-thread: some apps do not return from Invoke until the dialog it opened is closed.
    /// </summary>
    static string? Run(Action call, string done)
    {
        Exception? failed = null;
        var t = new Thread(() => { try { call(); } catch (Exception e) { failed = e; } }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        if (!t.Join(1500)) return done;
        return failed is null ? done : null;
    }
}
