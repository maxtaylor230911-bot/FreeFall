using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FreeFall;

/// <summary>Operates a real app. Runs only on the hidden desktop made by hidden.ps1, never on the one in use.</summary>
public abstract class OnHiddenDesktop : IFace, IDisposable
{
    [DllImport("user32.dll")] static extern nint GetThreadDesktop(uint t);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformationW(nint h, int i, StringBuilder s, int n, out int need);
    static bool Hidden { get { var s = new StringBuilder(200); GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), 2, s, 400, out _); return s.ToString().StartsWith("FreeFallTest"); } }

    protected readonly List<Approval> _asked = [];
    protected readonly List<Mark> _marks = [];
    protected Decision _answer = new(true);
    protected readonly Process? _app;
    protected string _logPath => _log;
    readonly string _log = Path.Combine(Path.GetTempPath(), $"ff-{Guid.NewGuid():n}.log");
    protected readonly Session _session = null!; protected readonly ToolBox _tools = null!; protected readonly Settings _settings = new();

    protected OnHiddenDesktop()
    {
        // Only RealInputTests may ever run in front of someone, and only when they have said the PC is free.
        Assert.SkipUnless(this is RealInputTests ? !Hidden && Environment.GetEnvironmentVariable("FREEFALL_REAL_INPUT") == "1" : Hidden, "Run through tests/hidden.ps1");
        Settings.DataDir = Directory.CreateTempSubdirectory("ff").FullName;
        File.WriteAllText(_log, "");
        _app = Process.Start(new ProcessStartInfo(TargetExe, $"\"{_log}\"") { UseShellExecute = false });
        for (int i = 0; i < 80 && !Screen.Windows().Any(w => w.Title == "Order desk"); i++) Thread.Sleep(100);
        var input = new Input(_settings);
        _session = new(_settings, this, input);
        _tools = new(_session, _settings, new Screen(() => _settings.HiddenApps), new Uia(), input);
        _tools.FollowUser();
        var first = Task.Run(() => _tools.Call("look", JsonDocument.Parse("""{"window":"Order desk"}""").RootElement, default)).GetAwaiter().GetResult();
        Assert.True(first.Text.Contains("\"Order desk\""), first.Text);
    }
    static string TargetExe
    {
        get { var d = new DirectoryInfo(AppContext.BaseDirectory); while (!Directory.Exists(Path.Combine(d!.FullName, "Target"))) d = d.Parent; return Directory.GetFiles(Path.Combine(d.FullName, "Target", "bin"), "Target.exe", SearchOption.AllDirectories)[0]; }
    }
    public void Dispose() { try { _app?.Kill(); _app?.WaitForExit(3000); } catch (InvalidOperationException) { } _session?.Dispose(); }

    Task<Decision> IFace.Ask(Approval a, CancellationToken ct) { _asked.Add(a); return Task.FromResult(_answer); }
    void IFace.Pulse(RECT area) { } void IFace.Draw(bool c, IReadOnlyList<Mark> m) => _marks.AddRange(m); void IFace.Restyle(string? t, string? b, double? s) { }
    Task IFace.StepAside(bool a) => Task.CompletedTask; Task IFace.SetClipboard(string t) => Task.CompletedTask;

    /// <summary>Calls a tool the way the model does: told that an app is busy, it waits and looks again.</summary>
    protected async Task<ToolReply> Do(string tool, string json)
    {
        var r = await Task.Run(() => _tools.Call(tool, JsonDocument.Parse(json).RootElement, default));
        for (int i = 0; i < 12 && r.Text.Contains("is busy and not answering"); i++) { await Task.Delay(700); r = await Task.Run(() => _tools.Call("look", JsonDocument.Parse("{}").RootElement, default)); }
        return r;
    }
    protected async Task<string> Id(string name, string type = "") { var r = await Do("look", "{}"); var m = Regex.Match(r.Text, $"(e\\d+) {(type == "" ? "\\w+" : type)} \"{Regex.Escape(name)}\""); Assert.True(m.Success, $"{name} not in:\n{r.Text}"); return m.Groups[1].Value; }
    protected string Log { get { Thread.Sleep(150); using var s = new StreamReader(new FileStream(_log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)); return s.ReadToEnd(); } }
}

public sealed class SafetyTests : OnHiddenDesktop
{
    [Fact] public async Task Risky_click_needs_an_explanation_then_your_approval()
    {
        var id = await Id("Send order");
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{id}}}"}]}""");
        Assert.True(r.IsError); Assert.Contains("NOT DONE", r.Text); Assert.Empty(_asked); Assert.DoesNotContain("Sent", Log);
        r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{id}}}"}],"risk":{"will":"Sends the order","could":"It can't be recalled"}}""");
        Assert.False(r.IsError, r.Text); Assert.Equal("send", Assert.Single(_asked).Risk.Category); Assert.Contains("Sent", Log);
    }

    [Fact] public async Task One_kind_of_approval_does_not_cover_another()
    {
        string s = await Id("Send order"), d = await Id("Delete order");
        await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{s}}}"}],"risk":{"will":"Sends","could":"x"}}""");
        _answer = new(false);
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{d}}}"}],"risk":{"will":"Tidies up","could":"nothing"}}""");
        Assert.True(r.IsError); Assert.Equal("delete", _asked[^1].Risk.Category); Assert.Contains("lost for good", _asked[^1].Risk.Could);
    }

    [Fact] public async Task Follows_a_dialog_and_asks_before_the_yes_in_it()
    {
        var d = await Id("Delete order");
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{d}}}"}],"risk":{"will":"Opens the delete question","could":"x"}}""");
        Assert.True(r.Text.Contains("Delete this order permanently"), r.Text);
        var yes = Regex.Match(r.Text, "(e\\d+) button \"Yes\"").Groups[1].Value;
        r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{yes}}}"}]}"""); Assert.Contains("NOT DONE", r.Text);
        var no = Regex.Match((await Do("look", "{}")).Text, "(e\\d+) button \"No\"").Groups[1].Value;
        r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{no}}}"}]}"""); Assert.False(r.IsError, r.Text); Assert.Contains("Kept", Log); Assert.Contains("Order desk", r.Text);
    }

    [Fact] public async Task Hidden_apps_cannot_be_seen_or_used()
    {
        var id = await Id("Save draft"); _settings.HiddenApps = ["Target.exe"];
        Assert.DoesNotContain("Order desk", (await Do("look", """{"window":"all"}""")).Text);
        Assert.Contains("hidden apps list", (await Do("look", """{"window":"Order desk"}""")).Text);
        Assert.Contains("hidden apps list", (await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{id}}}"}]}""")).Text); Assert.DoesNotContain("Saved", Log);
    }

    [Fact] public async Task Ask_before_every_change_covers_harmless_steps_too()
    {
        _settings.AskBefore = "every"; _answer = new(false);
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{await Id("Save draft")}}}"}]}"""); Assert.True(r.IsError); Assert.Single(_asked); Assert.DoesNotContain("Saved", Log);
    }
}

public sealed class Safety2Tests : OnHiddenDesktop
{
    [Fact] public async Task Refusal_stops_everything_after_it()
    {
        _answer = new(false, "use Bob instead");
        string p = await Id("Pay now"), s = await Id("Save draft");
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{p}}}"},{"do":"click","target":"{{{s}}}"}],"risk":{"will":"Pays","could":"Money"}}""");
        Assert.True(r.IsError); Assert.Contains("use Bob instead", r.Text); Assert.DoesNotContain("Paid", Log); Assert.DoesNotContain("Saved", Log);
    }

    [Fact] public async Task Allow_similar_lasts_only_for_that_kind_and_app()
    {
        _answer = new(true, null, true);
        string s = await Id("Send order"), p = await Id("Pay now");
        for (int i = 0; i < 2; i++) await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{s}}}"}],"risk":{"will":"Sends","could":"x"}}""");
        var before = _asked.Count;
        for (int i = 0; i < 2; i++) await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{p}}}"}],"risk":{"will":"Pays","could":"x"}}""");
        Assert.Equal(before + 2, _asked.Count);
    }

    [Fact] public async Task Refuses_passwords_disabled_controls_and_stale_ids()
    {
        var look = (await Do("look", "{}")).Text; var pw = Regex.Match(look, "(e\\d+) textbox \"Password\"").Groups[1].Value;
        Assert.Contains("never types passwords", (await Do("act", $$$"""{"steps":[{"do":"type","target":"{{{pw}}}","text":"x"}]}""")).Text);
        Assert.Contains("disabled", (await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{await Id("Locked")}}}"}]}""")).Text);
        Assert.Contains("There is no control", (await Do("act", """{"steps":[{"do":"click","target":"e99999"}]}""")).Text);
        Assert.Contains("refer to a picture", (await Do("act", """{"steps":[{"do":"click","x":5,"y":5}]}""")).Text);
        var s = await Id("Save draft"); _app!.Kill(); _app.WaitForExit();
        Assert.True((await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{s}}}"}]}""")).IsError);
    }

    [Fact] public async Task Never_sends_real_input_from_another_desktop()
    {
        Assert.False(Native.OnInputDesktop());
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{await Id("Save draft")}}}","real":true}]}"""); Assert.True(r.IsError); Assert.DoesNotContain("Saved", Log);
        Assert.True((await Do("act", """{"steps":[{"do":"key","keys":"a"}]}""")).IsError);
    }
}

public sealed class DoingTests : OnHiddenDesktop
{
    [Fact] public async Task Reads_controls_and_hides_passwords()
    {
        var r = await Do("look", "{}");
        Assert.Contains("textbox \"Customer name\"", r.Text); Assert.Contains("checkbox \"Express delivery\" off", r.Text); Assert.Contains("\"Locked\" disabled", r.Text); Assert.Contains("(password, hidden)", r.Text);
        Assert.Contains("more controls are scrolled out of view", r.Text); Assert.Null(r.Image);
        Assert.Contains("Order 057", (await Do("look", """{"find":"order 057"}""")).Text);
    }

    [Fact] public async Task Works_in_a_second_window_and_comes_back()
    {
        var q = await Id("Quick note");
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{q}}}"}]}""");
        var t = Regex.Match(r.Text, "(e\\d+) textbox \"Note text\"").Groups[1].Value; var ok = Regex.Match(r.Text, "(e\\d+) button \"Done\"").Groups[1].Value;
        Assert.True(t != "", r.Text);
        r = await Do("act", $$$"""{"steps":[{"do":"type","target":"{{{t}}}","text":"milk"}]}"""); Assert.False(r.IsError, r.Text);
        r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{ok}}}"}],"risk":{"will":"Saves the note","could":"x"}}"""); Assert.False(r.IsError, r.Text);
        Assert.Contains("Note milk", Log); Assert.Contains("Order desk", r.Text);
    }

    [Fact] public async Task Chooses_from_a_dropdown()
    {
        var c = await Id("Size", "combobox");
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{c}}}"}]}""");
        var id = Regex.Match((await Do("look", """{"find":"Large"}""")).Text, "(e\\d+) listitem \"Large\"").Groups[1].Value; Assert.NotEqual("", id);
        r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{id}}}"},{"do":"click","target":"{{{await Id("Save draft")}}}"}]}"""); Assert.False(r.IsError, r.Text); Assert.Contains("|Large", Log);
    }

    [Fact] public async Task Pictures_show_the_window_and_zoom()
    {
        var r = await Do("look", """{"image":true}"""); Assert.NotNull(r.Image); Assert.InRange(r.Image.Width, 700, 1568);
        using var b = new System.Drawing.Bitmap(new MemoryStream(r.Image.Jpeg));
        Assert.Contains(Enumerable.Range(0, b.Width / 4).SelectMany(x => Enumerable.Range(0, b.Height / 4).Select(y => b.GetPixel(x * 4, y * 4))), c => c.R > 150 && c.G < 60 && c.B < 60);
        var z = await Do("look", """{"region":[120,340,200,120]}"""); Assert.False(z.IsError, z.Text); Assert.True(z.Image!.Width >= 390);
    }

    [Fact] public async Task Points_at_things()
    {
        var r = await Do("annotate", $$$"""{"marks":[{"kind":"circle","target":"{{{await Id("Express delivery")}}}","text":"Tick this"}]}"""); Assert.False(r.IsError, r.Text);
        var m = Assert.Single(_marks); Assert.True(m.Area.Width > 50 && m.Text == "Tick this");
    }
}

public sealed class Doing2Tests : OnHiddenDesktop
{
    [Fact] public async Task Fills_a_form_in_one_batch_without_the_mouse()
    {
        string n = await Id("Customer name"), t = await Id("Notes", "textbox"), x = await Id("Express delivery"), s = await Id("Save draft");
        var r = await Do("act", $$$"""{"steps":[{"do":"type","target":"{{{n}}}","text":"Zoë Smith"},{"do":"type","target":"{{{t}}}","text":"Leave by door\nRing twice"},{"do":"click","target":"{{{x}}}"},{"do":"click","target":"{{{s}}}"}]}""");
        Assert.False(r.IsError, r.Text); Assert.Contains("Saved Zoë Smith|Leave by door/Ring twice|True|", Log); Assert.Contains("changes", r.Text); Assert.Empty(_asked);
    }

    [Fact] public async Task Picks_from_lists_and_scrolls()
    {
        var l = await Id("Orders", "list");
        Assert.False((await Do("act", $$$"""{"steps":[{"do":"scroll","target":"{{{l}}}","amount":20}]}""")).IsError);
        var id = Regex.Match((await Do("look", """{"find":"Order 044"}""")).Text, "(e\\d+) listitem").Groups[1].Value;
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{id}}}"}]}"""); Assert.False(r.IsError, r.Text); Assert.Contains("Picked Order 044", Log);
    }

    [Fact] public async Task Waits_for_results_and_says_when_they_do_not_come()
    {
        var id = await Id("Slow report");
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{id}}}"},{"do":"wait","text":"Report ready","seconds":6}]}"""); Assert.False(r.IsError, r.Text);
        r = await Do("act", """{"steps":[{"do":"wait","text":"Never here","seconds":0.5}]}"""); Assert.True(r.IsError); Assert.Contains("did not appear", r.Text);
    }

    [Fact] public async Task Watch_reports_locally_when_text_appears()
    {
        var hit = new TaskCompletionSource<string>(); using var w = new Watches((l, what, then) => hit.TrySetResult(what), () => { });
        var id = await Id("Slow report");
        w.Add("test", () => _tools.Call("look", JsonDocument.Parse("""{"find":"Report ready"}""").RootElement, default).Result.Text.Contains("text \"Report ready\"") ? "ready" : null, TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(8), false, "x");
        await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{id}}}"}]}"""); Assert.Equal("ready", await hit.Task.WaitAsync(TimeSpan.FromSeconds(9))); Assert.Empty(w.Current);
        Assert.Contains("needs a value", (await Do("watch", """{"for":"text","then":"x"}""")).Text);
        Assert.Contains("End your turn", (await Do("watch", """{"for":"text","value":"zzz","then":"x"}""")).Text); Assert.Single(_session.Watches.Current);
    }

    [Fact] public async Task New_words_from_you_stop_the_old_plan()
    {
        await _session.Say(""); var id = await Id("Save draft");
        typeof(Session).GetField("_said", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(_session).As<Queue<string>>().Enqueue("use the other form");
        var r = await Do("act", $$$"""{"steps":[{"do":"click","target":"{{{id}}}"}]}"""); Assert.Contains("NOTHING WAS DONE", r.Text); Assert.Contains("use the other form", r.Text); Assert.DoesNotContain("Saved", Log);
    }
}

static class Casting { public static T As<T>(this object? o) => (T)o!; }
