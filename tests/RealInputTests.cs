using System.Diagnostics;
using System.Text.RegularExpressions;
using FreeFall;

/// <summary>
/// The one set of tests that moves the real mouse and types on the real keyboard, in its own small window.
/// Runs only with FREEFALL_REAL_INPUT=1, when nobody is using the PC. Touching the mouse pauses it.
/// </summary>
public sealed class RealInputTests : OnHiddenDesktop
{
    [Fact] public async Task Mouse_and_keyboard_do_what_they_should()
    {
        var bad = 0;
        Native.GetCursorPos(out var start);
        string save = await Id("Save draft"), name = await Id("Customer name"), express = await Id("Express delivery"), list = await Id("Orders", "list");
        async Task Go(string steps, string expect) { var w = Stopwatch.StartNew(); var r = await Do("act", $"{{\"steps\":[{steps}]}}"); var ms = w.ElapsedMilliseconds;
            for (int i = 0; i < 12 && !r.IsError && !Log.Contains(expect); i++) await Task.Delay(150);
            var ok = !r.IsError && Log.Contains(expect); if (!ok) bad++;
            Console.WriteLine($"    {(ok ? "ok  " : "FAIL")} {ms,5} ms ({w.ElapsedMilliseconds}) {expect}");
            if (!ok) Console.WriteLine($"--- {r.Text}\n--- log: {Log}\n--- in front: {Screen.Info(Native.GetForegroundWindow())?.Title == "Order desk"}\n{(await Do("look", "{\"window\":\"Order desk\"}")).Text}"); }
        await Go($$"""{"do":"click","target":"{{express}}","real":true}""", "Express True");
        await Go($$"""{"do":"click","target":"{{save}}","real":true}""", "Saved |");
        await Go($$"""{"do":"click","target":"{{name}}","real":true},{"do":"key","keys":"ctrl+a"},{"do":"type","text":"Zoë 日本 ok"},{"do":"click","target":"{{save}}","real":true}""", "Saved Zoë 日本 ok|");
        await Go($$"""{"do":"scroll","target":"{{list}}","amount":5}""", "");
        var pic = await Do("look", """{"image":true}"""); Assert.NotNull(pic.Image);
        // Find the red disc in the picture and click it by position, as Claude would.
        using var b = new System.Drawing.Bitmap(new MemoryStream(pic.Image.Jpeg));
        long sx = 0, sy = 0, n = 0;
        for (int x = 0; x < b.Width; x += 2) for (int y = 0; y < b.Height; y += 2) { var c = b.GetPixel(x, y); if (c.R > 150 && c.G < 60 && c.B < 60) { sx += x; sy += y; n++; } }
        Assert.True(n > 100, "No red disc in the picture");
        await Go($$"""{"do":"click","x":{{sx / n}},"y":{{sy / n}}}""", "Canvas ");
        var at = Regex.Match(Log, @"Canvas (\d+),(\d+)");
        Assert.InRange(int.Parse(at.Groups[1].Value), 60, 80); Assert.InRange(int.Parse(at.Groups[2].Value), 60, 80);
        Native.GetCursorPos(out var end);
        Console.WriteLine($"    pointer started at {start.X},{start.Y} and ended at {end.X},{end.Y}");
        Assert.Equal(0, bad);
    }
}
