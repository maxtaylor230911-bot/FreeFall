using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace FreeFall.UI;

/// <summary>A see-through sheet over one monitor, for pointing things out. Clicks pass through it.</summary>
public sealed class Overlay : Window
{
    readonly MonitorInfo _mon;
    readonly Canvas _canvas = new();
    readonly List<(List<UIElement> Parts, Rect Area, Button Close)> _marks = [];
    readonly DispatcherTimer _hover = new() { Interval = TimeSpan.FromMilliseconds(60) };
    nint _h;

    public Overlay(MonitorInfo mon)
    {
        _mon = mon;
        Title = "FreeFall drawings"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; Topmost = true; ShowActivated = false; Content = _canvas; WindowStartupLocation = WindowStartupLocation.Manual;
        Left = mon.Bounds.Left; Top = mon.Bounds.Top; Width = 10; Height = 10;
        _hover.Tick += (_, _) => Hover();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _h = new WindowInteropHelper(this).Handle;
        Through(true);
        Native.SetWindowDisplayAffinity(_h, Native.WDA_EXCLUDEFROMCAPTURE);
        Native.SetWindowPos(_h, -1, _mon.Bounds.Left, _mon.Bounds.Top, _mon.Bounds.Width, _mon.Bounds.Height, 0x10);
    }

    void Through(bool on)
    {
        var s = (long)Native.GetWindowLong(_h, Native.GWL_EXSTYLE) | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE;
        Native.SetWindowLong(_h, Native.GWL_EXSTYLE, (nint)(on ? s | Native.WS_EX_TRANSPARENT : s & ~Native.WS_EX_TRANSPARENT));
    }

    public bool Holds(RECT r) => _mon.Bounds.Contains((r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2);
    double Scale => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? _mon.Scale;
    Point P(double x, double y) => new((x - _mon.Bounds.Left) / Scale, (y - _mon.Bounds.Top) / Scale);
    Rect R(RECT r) => new(P(r.Left, r.Top), P(Math.Max(r.Right, r.Left), Math.Max(r.Bottom, r.Top)));

    public static Color? Parse(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        try { return ColorConverter.ConvertFromString(s.Trim()) as Color?; } catch (FormatException) { return null; }
    }

    /// <summary>A brief ring where FreeFall is acting, since the pointer usually stays yours.</summary>
    public void Pulse(RECT area)
    {
        var r = R(area); r.Inflate(4, 4);
        if (r.Width > 700 || r.Height > 300) return;
        var box = new Rectangle { Width = r.Width, Height = r.Height, RadiusX = 5, RadiusY = 5, Stroke = (Brush)Application.Current.FindResource("Accent"), StrokeThickness = 2 };
        Canvas.SetLeft(box, r.X); Canvas.SetTop(box, r.Y);
        _canvas.Children.Add(box);
        var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(520)) { BeginTime = TimeSpan.FromMilliseconds(180) };
        a.Completed += (_, _) => _canvas.Children.Remove(box);
        box.BeginAnimation(OpacityProperty, a);
    }

    public void Clear()
    {
        foreach (var m in _marks) { foreach (var p in m.Parts) _canvas.Children.Remove(p); _canvas.Children.Remove(m.Close); }
        _marks.Clear(); _hover.Stop(); if (_h != 0) Through(true);
    }

    public void Add(Mark m)
    {
        var color = Parse(m.Color) ?? Color.FromRgb(0xE0, 0x4F, 0x1A);
        var ink = new SolidColorBrush(color);
        var r = R(m.Area);
        if (r.Width < 4 && m.Kind is "circle") r = new(r.X - 24, r.Y - 24, 48, 48);
        var parts = new List<UIElement>();
        var area = r;
        switch (m.Kind)
        {
            case "circle":
                area.Inflate(Math.Max(8, r.Width * 0.12), Math.Max(8, r.Height * 0.2));
                parts.Add(At(new Ellipse { Width = area.Width, Height = area.Height, Stroke = ink, StrokeThickness = 3 }, area.X, area.Y)); break;
            case "box": area.Inflate(5, 5); parts.Add(At(new Rectangle { Width = area.Width, Height = area.Height, Stroke = ink, StrokeThickness = 3, RadiusX = 3, RadiusY = 3 }, area.X, area.Y)); break;
            case "highlight": parts.Add(At(new Rectangle { Width = Math.Max(4, area.Width), Height = Math.Max(4, area.Height), Fill = new SolidColorBrush(Color.FromArgb(70, color.R, color.G, color.B)) }, area.X, area.Y)); break;
            case "arrow":
                // With only a target, the arrow comes in from the side with more room.
                var tip = P(m.To.X, m.To.Y); var tail = new Point(r.X, r.Y);
                if (r.Width > 1) { var left = r.X > ActualWidth / 2; tip = new(left ? r.Left - 4 : r.Right + 4, r.Y + r.Height / 2); tail = new(tip.X + (left ? -90 : 90), tip.Y + (tip.Y > 80 ? -50 : 50)); }
                parts.Add(Arrow(tail, tip, ink)); area = new Rect(tail, tip); break;
        }
        if (m.Text.Length > 0)
        {
            var label = new Border
            {
                Background = (Brush)Application.Current.FindResource("Back"), BorderBrush = ink, BorderThickness = new(1.5), CornerRadius = new(4), Padding = new(9, 5, 9, 6), MaxWidth = 300,
                Child = new TextBlock { Text = m.Text, TextWrapping = TextWrapping.Wrap, FontSize = 14, FontFamily = (FontFamily)Application.Current.FindResource("Ui"), Foreground = (Brush)Application.Current.FindResource("Ink") }
            };
            label.Measure(new(300, double.PositiveInfinity));
            var s = label.DesiredSize;
            double w = _mon.Bounds.Width / Scale, h = _mon.Bounds.Height / Scale;
            double x = m.Kind == "arrow" ? area.X + (area.Width < 0 ? 0 : 0) : area.X, y = area.Bottom + 8;
            if (y + s.Height > h - 8) y = area.Top - s.Height - 8;
            if (m.Kind == "note" && r.Width < 4) { x = r.X; y = r.Y; }
            x = Math.Clamp(x, 8, Math.Max(8, w - s.Width - 8)); y = Math.Clamp(y, 8, Math.Max(8, h - s.Height - 8));
            parts.Add(At(label, x, y));
            area.Union(new Rect(x, y, s.Width, s.Height));
        }
        if (parts.Count == 0) return;
        var close = new Button { Content = "\uE8BB", Width = 22, Height = 22, FontSize = 9, Style = (Style)Application.Current.FindResource("Plain"), MinHeight = 22, Padding = new(0), FontFamily = (FontFamily)Application.Current.FindResource("Icons"), Visibility = Visibility.Collapsed };
        At(close, Math.Max(2, area.Left - 11), Math.Max(2, area.Top - 11));
        foreach (var p in parts) { p.Opacity = 0; _canvas.Children.Add(p); p.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160))); }
        _canvas.Children.Add(close);
        var mark = (parts, area, close);
        close.Click += (_, _) => { foreach (var p in parts) _canvas.Children.Remove(p); _canvas.Children.Remove(close); _marks.Remove(mark); Through(true); if (_marks.Count == 0) _hover.Stop(); };
        _marks.Add(mark);
        _hover.Start();
    }

    static T At<T>(T e, double x, double y) where T : UIElement { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); return e; }

    static Path Arrow(Point a, Point b, Brush ink)
    {
        var d = b - a; if (d.Length < 1) d = new(1, 0); d.Normalize();
        var n = new Vector(-d.Y, d.X);
        var g = new GeometryGroup();
        g.Children.Add(new LineGeometry(a, b));
        g.Children.Add(new PathGeometry([new PathFigure(b - d * 14 + n * 8, [new LineSegment(b, true), new LineSegment(b - d * 14 - n * 8, true)], false)]));
        return new Path { Data = g, Stroke = ink, StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round };
    }

    /// <summary>Shows a drawing's X when you point at it, and lets only that X be clicked.</summary>
    void Hover()
    {
        Native.GetCursorPos(out var c);
        var p = P(c.X, c.Y);
        var onClose = false;
        foreach (var m in _marks)
        {
            var near = m.Area; near.Inflate(14, 14);
            m.Close.Visibility = near.Contains(p) ? Visibility.Visible : Visibility.Collapsed;
            if (m.Close.Visibility == Visibility.Visible && new Rect(Canvas.GetLeft(m.Close), Canvas.GetTop(m.Close), 22, 22).Contains(p)) onClose = true;
        }
        Through(!onClose);
    }

    internal Canvas Sheet => _canvas;
}
