// A small app for the tests to operate. It writes down everything that is done to it.
using System.Text.Json;

// The text-input service does not run on a hidden desktop, and waiting for it would freeze this app.
if (Environment.GetEnvironmentVariable("TARGET_IME") is null) ImmDisableIME(-1);
[System.Runtime.InteropServices.DllImport("imm32.dll")] static extern bool ImmDisableIME(int thread);
ApplicationConfiguration.Initialize();
var log = args.Length > 0 ? args[0] : Path.Combine(Path.GetTempPath(), "target.log");
void Note(string s) => File.AppendAllText(log, s + "\n");

var f = new Quiet { Text = "Order desk", Width = 760, Height = 620, StartPosition = FormStartPosition.Manual, Left = 60, Top = 60 };
var name = new TextBox { Left = 130, Top = 20, Width = 240, AccessibleName = "Customer name" };
var secret = new TextBox { Left = 130, Top = 50, Width = 240, UseSystemPasswordChar = true, AccessibleName = "Password" };
var notes = new TextBox { Left = 130, Top = 80, Width = 380, Height = 90, Multiline = true, AccessibleName = "Notes", ScrollBars = ScrollBars.Vertical };
var express = new CheckBox { Left = 130, Top = 180, Width = 200, Text = "Express delivery" };
var size = new ComboBox { Left = 130, Top = 210, Width = 160, DropDownStyle = ComboBoxStyle.DropDownList, AccessibleName = "Size" };
size.Items.AddRange(["Small", "Medium", "Large"]);
var list = new ListBox { Left = 540, Top = 20, Width = 180, Height = 200, AccessibleName = "Orders" };
for (int i = 1; i <= 60; i++) list.Items.Add($"Order {i:000}");
var status = new Label { Left = 20, Top = 520, Width = 700, Height = 24, Text = "Ready" };
void Say(string s) { status.Text = s; Note(s); }
Button B(string t, int x, int y, Action a, int w = 130) { var b = new Button { Text = t, Left = x, Top = y, Width = w, Height = 30 }; b.Click += (_, _) => f.BeginInvoke(a); f.Controls.Add(b); return b; } // after the press has returned: windows opened during it are not drawn on a hidden desktop

B("Save draft", 130, 250, () => Say($"Saved {name.Text}|{notes.Text.ReplaceLineEndings("/")}|{express.Checked}|{size.Text}"));
B("Send order", 270, 250, () => Say($"Sent {name.Text}"));
B("Delete order", 410, 250, () =>
{
    var d = new Quiet { Text = "Confirm", Width = 420, Height = 160, Owner = f, StartPosition = FormStartPosition.CenterParent };
    d.Controls.Add(new Label { Left = 10, Top = 10, Width = 380, Text = "Delete this order permanently? This cannot be undone." });
    foreach (var (t, x, said) in new[] { ("Yes", 10, "Deleted"), ("No", 100, "Kept") }) { var b = new Button { Text = t, Left = x, Top = 60 }; b.Click += (_, _) => { d.Close(); Say(said); }; d.Controls.Add(b); }
    d.Show();
});
B("Pay now", 550, 250, () => Say("Paid"));
B("Slow report", 130, 290, async () => { Say("Working"); await Task.Delay(1500); Say("Report ready"); });
var locked = B("Locked", 270, 290, () => Say("Impossible")); locked.Enabled = false;
B("Quick note", 410, 290, () => { var d = new Quiet { Text = "Quick note", Width = 320, Height = 160, Owner = f, StartPosition = FormStartPosition.CenterParent }; var t = new TextBox { Left = 10, Top = 10, Width = 200, AccessibleName = "Note text" }; var ok = new Button { Text = "Done", Left = 10, Top = 50 }; ok.Click += (_, _) => { Say("Note " + t.Text); d.Close(); }; d.Controls.Add(t); d.Controls.Add(ok); d.Show(); });
var canvas = new Panel { Left = 130, Top = 340, Width = 400, Height = 160, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
canvas.Paint += (_, e) => { e.Graphics.FillEllipse(Brushes.Firebrick, 40, 40, 60, 60); e.Graphics.FillRectangle(Brushes.SteelBlue, 260, 50, 80, 50); };
canvas.MouseDown += (_, e) => Say($"Canvas {e.X},{e.Y}");
express.CheckedChanged += (_, _) => Note($"Express {express.Checked}");
list.SelectedIndexChanged += (_, _) => Say($"Picked {list.SelectedItem}");
f.Controls.AddRange([new Label { Text = "Customer", Left = 20, Top = 23 }, name, new Label { Text = "Password", Left = 20, Top = 53 }, secret, new Label { Text = "Notes", Left = 20, Top = 83 }, notes, express, size, list, canvas, status]);
f.FormClosed += (_, _) => Note("Closed");
Application.Run(f);

/// <summary>Opens without taking focus, which Windows would otherwise wait seconds for on a hidden desktop.</summary>
sealed class Quiet : Form { protected override bool ShowWithoutActivation => true; }
