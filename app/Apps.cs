using System.Diagnostics;
using System.IO;

namespace FreeFall;

/// <summary>Finds installed apps by the name people use for them, Store apps included.</summary>
public static class Apps
{
    static List<(string Name, string Id)>? _all;
    static DateTime _read;
    static readonly Lock Gate = new();

    static List<(string Name, string Id)> All()
    {
        lock (Gate)
        {
            if (_all is not null && DateTime.Now - _read < TimeSpan.FromMinutes(5)) return _all;
            var list = new List<(string, string)>();
            var t = new Thread(() =>
            {
                try
                {
                    dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                    foreach (dynamic i in shell.NameSpace("shell:AppsFolder").Items()) list.Add(((string)i.Name, (string)i.Path));
                }
                catch (Exception e) when (e is System.Runtime.InteropServices.COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start(); t.Join(8000);
            _read = DateTime.Now;
            return _all = list;
        }
    }

    public static (string Name, string Id)? Find(string name) => Pick(All(), name);

    public static (string Name, string Id)? Pick(IEnumerable<(string Name, string Id)> apps, string name)
    {
        var n = name.Trim();
        if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n[..^4];
        static bool Has(string a, string b) => a.Contains(b, StringComparison.OrdinalIgnoreCase);
        var list = apps.Where(a => Has(n, "uninstall") || !Has(a.Name, "uninstall")).ToList();
        foreach (var test in new Func<string, bool>[]
        {
            a => a.Equals(n, StringComparison.OrdinalIgnoreCase),
            a => a.StartsWith(n + " ", StringComparison.OrdinalIgnoreCase),
            a => a.EndsWith(" " + n, StringComparison.OrdinalIgnoreCase),
            a => n.Length >= 3 && Has(a, n)
        })
            if (list.Where(a => test(a.Name)).OrderBy(a => a.Name.Length).FirstOrDefault() is { Name: not null } hit) return hit;
        return null;
    }

    static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["settings"] = "ms-settings:", ["file explorer"] = "explorer.exe", ["explorer"] = "explorer.exe", ["files"] = "explorer.exe",
        ["task manager"] = "taskmgr.exe", ["control panel"] = "control.exe", ["edge"] = "msedge.exe", ["chrome"] = "chrome.exe", ["vs code"] = "code"
    };

    /// <summary>Opens a web address, file, folder or app. Returns what was opened.</summary>
    public static string Open(string target)
    {
        target = target.Trim().Trim('"');
        if (Known.TryGetValue(target, out var k)) target = k;
        var looksLikePath = target.Contains('\\') || target.Contains('/') || target.StartsWith('~') || target.Contains('%');
        if (!target.Contains("://") && looksLikePath && !target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            var full = Files.Full(target);
            if (!File.Exists(full) && !Directory.Exists(full)) throw new ToolError($"There is nothing at {full}.");
            Start(full);
            return full;
        }
        var isUri = System.Text.RegularExpressions.Regex.IsMatch(target, @"^[a-z][a-z0-9+.-]{2,}:", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (isUri) { Start(target); return target; }
        if (Find(target) is { } app)
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"shell:AppsFolder\\{app.Id}\"") { UseShellExecute = false })?.Dispose();
            return app.Name;
        }
        if (System.Text.RegularExpressions.Regex.IsMatch(target, @"^[\w-]+(\.[\w-]+)+(/.*)?$") && !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { Start("https://" + target); return "https://" + target; }
        Start(target);
        return target;
    }

    static void Start(string what)
    {
        try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true, WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception e) { throw new ToolError($"Windows could not open \"{what}\": {e.Message}"); }
    }
}
