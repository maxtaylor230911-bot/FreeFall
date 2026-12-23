using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FreeFall;
using FreeFall.UI;

/// <summary>Draws the real interface off screen and saves pictures of it, to look at and to check for cut-off text.</summary>
public sealed class LookTests
{
    static readonly string Out = Directory.CreateDirectory(Environment.GetEnvironmentVariable("FREEFALL_SHOTS") ?? Path.Combine(Path.GetTempPath(), "freefall-shots")).FullName;

    static void Shoot(FrameworkElement e, string name, Brush? under = null)
    {
        e.UpdateLayout();
        var (w, h) = (e.ActualWidth, e.ActualHeight);
        var v = new DrawingVisual();
        using (var d = v.RenderOpen())
        {
            if (under is not null) d.DrawRectangle(under, null, new Rect(0, 0, w + 24, h + 24));
            d.DrawRectangle(new VisualBrush(e) { Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(VisualTreeHelper.GetOffset(e).X, VisualTreeHelper.GetOffset(e).Y, w, h) }, null, new Rect(12, 12, w, h));
        }
        var b = new RenderTargetBitmap((int)((w + 24) * 1.5), (int)((h + 24) * 1.5), 144, 144, PixelFormats.Pbgra32);
        b.Render(v);
        var p = new PngBitmapEncoder();
        p.Frames.Add(BitmapFrame.Create(b));
        using var f = File.Create(Path.Combine(Out, name + ".png"));
        p.Save(f);
    }

    [Fact] public void Interface()
    {
        Assert.SkipUnless(!Native.OnInputDesktop(), "Run through tests/hidden.ps1");
        Exception? bad = null;
        var t = new Thread(() =>
        {
            try
            {
                Settings.DataDir = Directory.CreateTempSubdirectory("ff").FullName;
                var app = new App();
                app.Startup += async (_, _) => { try { app.Boot(false); await All(app); } catch (Exception e) { bad = e; } finally { app.Quit(); } };
                app.Run();
            }
            catch (Exception e) { bad = e; }
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        Assert.True(t.Join(50000), "The interface got stuck");
        if (bad is not null) Assert.Fail(bad.ToString());
    }

    static async Task All(App app)
    {
        var bar = app.Bar; var s = app.Session;
        void Set(string prop, object v) { typeof(Session).GetProperty(prop)!.SetValue(s, v); bar.Refresh(); }
        static RECT Box(int x, int y, int w, int h) => new() { Left = x, Top = y, Right = x + w, Bottom = y + h };
        foreach (var dark in new[] { false, true })
        {
            app.Theme(dark);
            var n = dark ? "dark" : "light";
            var under = new SolidColorBrush(dark ? Color.FromRgb(20, 24, 30) : Color.FromRgb(205, 212, 220));
            var root = (FrameworkElement)bar.Content;
            Set("Mood", Mood.Idle); Set("LastReply", ""); Set("LastStep", ""); await Task.Delay(400); Shoot(root, $"bar-1-idle-{n}", under);
            Set("Mood", Mood.Acting); Set("LastStep", "Typing \"Zoë Smith\" into Customer name"); await Task.Delay(400); Shoot(root, $"bar-2-working-{n}", under);
            Set("LastReply", "The order for Zoë Smith is saved as a draft with express delivery. I have not sent it: the address field is empty, and the shop needs one before it will accept the order. What is the address?");
            Set("LastStep", ""); Set("Mood", Mood.Idle);
            s.Watches.Add("\"Export finished\" in Premiere Pro", () => null, TimeSpan.FromSeconds(30), TimeSpan.FromHours(1), false, "x");
            await Task.Delay(400); Shoot(root, $"bar-3-reply-{n}", under);
            foreach (var w in s.Watches.Current) s.Watches.Remove(w.Id);
            Set("LastReply", "");
            var i = 0;
            foreach (var (risk, will, could, detail) in new[] {
                (RiskRules.Send, "Sends the email \"Invoice for March\" to ana@example.com and four other people.", "It can't be unsent. One of the addresses is outside your company.", "Click \"Send\" in Outlook"),
                (RiskRules.Shell("Remove-Item C:\\Work\\old -Recurse -Force"), "Deletes the folder C:\\Work\\old and the 214 files in it.", "The files skip the Recycle Bin, so they are gone for good unless you have a backup.", "Remove-Item -LiteralPath \"C:\\Work\\old\" -Recurse -Force"),
                (RiskRules.Declared, "Turns off notifications from every app until 08:00 tomorrow.", "You could miss calls and messages overnight.", string.Join("\n", Enumerable.Range(1, 14).Select(x => $"Set-ItemProperty -Path HKCU:\\Example\\App{x} -Name Enabled -Value 0"))) })
            {
                Assert.NotNull(risk);
                var ask = bar.AskAbout(new(risk, will, could, detail, "Outlook", []), default);
                await Task.Delay(350);
                var yes = (Button)bar.FindName("Yes");
                Assert.False(yes.IsEnabled, "Allow can be clicked too early");
                await Task.Delay(450);
                Assert.True(yes.IsEnabled, "Allow never becomes clickable");
                Shoot(root, $"card-{++i}-{n}", under);
                var card = (FrameworkElement)bar.FindName("Card"); var inside = (FrameworkElement)bar.FindName("CardIn");
                Assert.True(card.ActualHeight > 150 && Math.Abs(card.ActualHeight - inside.ActualHeight) < 1.5, $"The card is {card.ActualHeight} high but its content is {inside.ActualHeight}");
                Assert.True(root.ActualHeight + 20 <= bar.Height, "The card is taller than its window");
                bar.Answer(new(false));
                Assert.False((await ask).Allowed);
            }
            await Task.Delay(350); Shoot(root, $"bar-4-after-{n}", under);
            var set = new SettingsWindow(app);
            set.Show();
            for (int p = 0; p < 5; p++) { set.Show(p); await Task.Delay(120); Shoot((FrameworkElement)set.Content, $"settings-{p + 1}-{n}", (Brush)app.Resources["Back"]); }
            set.Close();
            var o = new Overlay(Screen.Monitors()[0]);
            o.Show();
            o.Add(new Mark("circle", Box(80, 60, 120, 30), default, "1. Tick Express delivery", ""));
            o.Add(new Mark("box", Box(420, 70, 160, 34), default, "2. Then press Save draft", ""));
            o.Add(new Mark("arrow", Box(760, 420, 120, 32), default, "The total appears here", ""));
            o.Add(new Mark("highlight", Box(80, 300, 300, 22), default, "", "#FFD400"));
            o.Add(new Mark("note", Box(80, 560, 1, 1), default, "A note by itself", ""));
            await Task.Delay(300); Shoot(o.Sheet, $"overlay-{n}", under);
            o.Close();
        }
    }
}
