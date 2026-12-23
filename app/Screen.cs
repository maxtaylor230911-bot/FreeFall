using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace FreeFall;

public sealed record WinInfo(nint Handle, string Title, string Process, uint Pid, RECT Rect, bool Minimized, bool Active)
{
    public string Label => $"w{Handle:x} {Process} \"{Text.Clip(Title, 90)}\"{(Minimized ? " minimized" : "")}{(Active ? " active" : "")}";
}

public sealed record MonitorInfo(int Index, nint Handle, RECT Bounds, RECT Work, double Scale, bool Primary);

/// <summary>A picture the model saw, and how its pixels map back to the screen.</summary>
public sealed record Shot(string Id, byte[] Jpeg, RECT Area, double Scale)
{
    public POINT ToScreen(double x, double y) => new(Area.Left + (int)Math.Round(x / Scale), Area.Top + (int)Math.Round(y / Scale));
    public int Width => (int)Math.Round(Area.Width * Scale);
    public int Height => (int)Math.Round(Area.Height * Scale);
}

public sealed class Screen(Func<IReadOnlyCollection<string>> hiddenApps)
{
    const int MaxEdge = 1568;
    static readonly uint Self = (uint)Environment.ProcessId;
    int _next;

    public bool IsHidden(string process) =>
        hiddenApps().Any(a => string.Equals(Path.GetFileNameWithoutExtension(a.Trim()), process, StringComparison.OrdinalIgnoreCase));

    public static string ProcessName(uint pid)
    {
        var path = Native.ProcessPath(pid);
        return path.Length > 0 ? Path.GetFileNameWithoutExtension(path) : "?";
    }

    /// <summary>Every visible top-level window, front to back. FreeFall's own are left out.</summary>
    /// <param name="undrawnOf">Also include this process's windows that have opened but not drawn yet.</param>
    public static List<WinInfo> Windows(bool untitled = false, uint undrawnOf = 0)
    {
        var active = Native.GetForegroundWindow();
        var list = new List<WinInfo>();
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h)) return true;
            var pid = Native.Pid(h);
            if (pid == Self || (pid != undrawnOf && Native.IsCloaked(h))) return true;
            var title = Native.Title(h);
            if (title.Length == 0 && !untitled) return true;
            var cls = Native.Class(h);
            if (cls is "Progman" or "WorkerW" && !untitled) return true;
            var min = Native.IsIconic(h);
            var r = Native.Bounds(h);
            if (!min && r.IsEmpty) return true;
            list.Add(new(h, title, ProcessName(pid), pid, r, min, h == active));
            return true;
        }, 0);
        return list;
    }

    public static List<MonitorInfo> Monitors()
    {
        var list = new List<MonitorInfo>();
        Native.EnumDisplayMonitors(0, 0, (nint m, nint dc, ref RECT r, nint l) =>
        {
            var i = new Native.MONITORINFO { cb = Marshal.SizeOf<Native.MONITORINFO>() };
            Native.GetMonitorInfoW(m, ref i);
            Native.GetDpiForMonitor(m, 0, out var dx, out _);
            list.Add(new(list.Count + 1, m, i.Monitor, i.Work, dx == 0 ? 1 : dx / 96.0, (i.Flags & 1) != 0));
            return true;
        }, 0);
        return list;
    }

    public Shot CaptureWindow(nint hwnd, RECT? part = null)
    {
        var info = Info(hwnd) ?? throw new ToolError("That window is gone.");
        if (IsHidden(info.Process)) throw new ToolError($"{info.Process} is on your hidden apps list, so FreeFall cannot look at it.");
        if (info.Minimized) throw new ToolError("That window is minimized. Restore it first.");
        Native.GetWindowRect(hwnd, out var outer);
        using var full = Grab(hwnd, outer) ?? throw new ToolError($"{info.Process} is not responding, so its window can't be captured. Wait, or tell the user.");
        var area = info.Rect.Intersect(outer);
        if (part is { } p) area = area.Intersect(p);
        if (area.IsEmpty) throw new ToolError("That region is outside the window.");
        if (IsBlank(full) && !info.Minimized && Native.OnInputDesktop()) return CaptureArea(area);
        return Encode(full, new RECT(outer.Left, outer.Top, outer.Right, outer.Bottom), area);
    }

    /// <summary>Copies the screen itself. Hidden apps are painted over before the picture is encoded.</summary>
    public Shot CaptureArea(RECT area)
    {
        using var bmp = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            var dst = g.GetHdc();
            var src = Native.GetDC(0);
            bool ok;
            try { ok = Native.BitBlt(dst, 0, 0, area.Width, area.Height, src, area.Left, area.Top, 0x00CC0020 | 0x40000000); }
            finally { Native.ReleaseDC(0, src); g.ReleaseHdc(dst); }
            if (!ok) throw new ToolError("The screen can't be captured right now. It may be locked.");
            foreach (var w in Windows(untitled: true).Where(w => !w.Minimized && IsHidden(w.Process)))
                g.FillRectangle(Brushes.Black, w.Rect.Left - area.Left, w.Rect.Top - area.Top, w.Rect.Width, w.Rect.Height);
        }
        return Encode(bmp, area, area);
    }

    public static WinInfo? Info(nint h) =>
        !Native.IsWindow(h) ? null
        : new(h, Native.Title(h), ProcessName(Native.Pid(h)), Native.Pid(h), Native.Bounds(h), Native.IsIconic(h), h == Native.GetForegroundWindow());

    Shot Encode(Bitmap src, RECT srcArea, RECT crop)
    {
        // Small regions are enlarged a little so fine text stays legible.
        var scale = Math.Min((double)MaxEdge / Math.Max(crop.Width, crop.Height), 2.0);
        if (scale > 1 && Math.Max(crop.Width, crop.Height) > 700) scale = 1;
        int w = Math.Max(1, (int)Math.Round(crop.Width * scale)), h = Math.Max(1, (int)Math.Round(crop.Height * scale));
        using var dst = new Bitmap(w, h, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(src, new Rectangle(0, 0, w, h),
                new Rectangle(crop.Left - srcArea.Left, crop.Top - srcArea.Top, crop.Width, crop.Height), GraphicsUnit.Pixel);
        }
        using var ms = new MemoryStream();
        var codec = ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid);
        using var ep = new EncoderParameters(1);
        ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 78L);
        dst.Save(ms, codec, ep);
        return new($"img{Interlocked.Increment(ref _next)}", ms.ToArray(), crop, scale);
    }

    /// <summary>Draws a window into a picture, or gives up: a frozen app would otherwise freeze FreeFall too.</summary>
    static Bitmap? Grab(nint hwnd, RECT size)
    {
        if (Native.IsBusy(hwnd, 400)) return null;
        var done = Task.Factory.StartNew(() =>
        {
            var b = new Bitmap(Math.Max(1, size.Width), Math.Max(1, size.Height), PixelFormat.Format32bppRgb);
            using var g = Graphics.FromImage(b);
            var dc = g.GetHdc();
            bool ok;
            try { ok = Native.PrintWindow(hwnd, dc, 2); } finally { g.ReleaseHdc(dc); }
            if (ok) return b;
            b.Dispose();
            return null;
        }, TaskCreationOptions.LongRunning);
        return done.Wait(1500) ? done.Result : null;
    }

    static bool IsBlank(Bitmap b)
    {
        for (int y = b.Height / 10; y < b.Height; y += Math.Max(1, b.Height / 12))
            for (int x = b.Width / 10; x < b.Width; x += Math.Max(1, b.Width / 12))
                if ((b.GetPixel(x, y).ToArgb() & 0xFFFFFF) != 0) return false;
        return true;
    }

    /// <summary>A cheap fingerprint of what a window shows, for noticing change without the model.</summary>
    public static ulong Fingerprint(nint hwnd, RECT? part = null)
    {
        Native.GetWindowRect(hwnd, out var r);
        if (r.IsEmpty || Native.IsIconic(hwnd)) return 0;
        using var full = Grab(hwnd, r);
        if (full is null) return 0;
        var a = part is { } p ? p.Intersect(r) : r;
        if (a.IsEmpty) return 0;
        var data = full.LockBits(new Rectangle(a.Left - r.Left, a.Top - r.Top, a.Width, a.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        try
        {
            ulong hash = 14695981039346656037;
            var row = new int[a.Width];
            for (int y = 0; y < a.Height; y += 2)
            {
                Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, a.Width);
                for (int x = 0; x < a.Width; x += 2) hash = (hash ^ (uint)(row[x] & 0xF8F8F8)) * 1099511628211;
            }
            return hash;
        }
        finally { full.UnlockBits(data); }
    }
}
