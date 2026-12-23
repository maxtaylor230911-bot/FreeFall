using System.IO;
using System.Text.Json;

namespace FreeFall;

public sealed class Settings
{
    public string Shortcut { get; set; } = "Ctrl+Shift+Space";
    /// <summary>haiku, sonnet or opus: the Claude model that drives.</summary>
    public string Model { get; set; } = "sonnet";
    /// <summary>deliberate, balanced or fast.</summary>
    public string ActionSpeed { get; set; } = "balanced";
    public string Instructions { get; set; } = "";
    /// <summary>impactful asks before risky actions; every asks before any change at all.</summary>
    public string AskBefore { get; set; } = "impactful";
    /// <summary>Operate controls directly and leave your pointer alone wherever that works.</summary>
    public bool KeepPointerFree { get; set; } = true;
    public List<string> HiddenApps { get; set; } = ["1Password", "Bitwarden", "KeePass", "KeePassXC", "LastPass", "Dashlane", "ProtonPass"];
    /// <summary>open listens until you mute; hold listens only while the talk key is down.</summary>
    public string MicMode { get; set; } = "open";
    public string TalkKey { get; set; } = "F7";
    public string Microphone { get; set; } = "";
    /// <summary>fast or accurate.</summary>
    public string SpeechModel { get; set; } = "fast";
    public bool EnglishOnly { get; set; } = true;
    /// <summary>center, left or right.</summary>
    public string Position { get; set; } = "center";

    public static string DataDir { get; set; } =
        Environment.GetEnvironmentVariable("FREEFALL_DATA") is { Length: > 0 } d ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FreeFall");

    static string FilePath => Path.Combine(DataDir, "settings.json");
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    public static Settings Load()
    {
        try { return (JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Json) ?? new()).Checked(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    /// <summary>Puts anything a hand-edited file got wrong back to its default.</summary>
    Settings Checked()
    {
        static string One(string v, string fallback, params string[] ok) => ok.Contains(v) ? v : fallback;
        Model = One(Model, "sonnet", "haiku", "sonnet", "opus");
        ActionSpeed = One(ActionSpeed, "balanced", "deliberate", "balanced", "fast");
        AskBefore = One(AskBefore, "impactful", "impactful", "every");
        MicMode = One(MicMode, "open", "open", "hold");
        SpeechModel = One(SpeechModel, "fast", "fast", "accurate");
        Position = One(Position, "center", "center", "left", "right");
        if (Shortcut is null || Keys.Hotkey(Shortcut) is null) Shortcut = "Ctrl+Shift+Space";
        if (TalkKey is null || !Keys.TryCode(TalkKey, out _)) TalkKey = "F7";
        HiddenApps ??= [];
        Instructions ??= "";
        Microphone ??= "";
        return this;
    }

    public void Save()
    {
        Directory.CreateDirectory(DataDir);
        var tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, FilePath, true);
    }
}

/// <summary>Short facts you asked FreeFall to keep between sessions.</summary>
public static class Memory
{
    static string FilePath => Path.Combine(Settings.DataDir, "memory.txt");
    public static string[] All()
    {
        try { return [.. File.ReadAllLines(FilePath).Where(l => l.Length > 0)]; } catch (IOException) { return []; }
    }
    public static void Add(string fact)
    {
        Directory.CreateDirectory(Settings.DataDir);
        File.WriteAllLines(FilePath, All().Append(Text.Clip(fact, 300)).Distinct().TakeLast(60));
    }
    public static int Forget(string part)
    {
        var all = All();
        var keep = all.Where(l => !l.Contains(part, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (keep.Length != all.Length) File.WriteAllLines(FilePath, keep);
        return all.Length - keep.Length;
    }
    public static void Reset() { if (File.Exists(FilePath)) File.Delete(FilePath); }
}

/// <summary>A local record of every action, one JSON object per line, kept for 14 days.</summary>
public static class ActionLog
{
    static readonly Lock Gate = new();
    public static string Dir => Path.Combine(Settings.DataDir, "logs");
    public static void Write(string kind, object data)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                File.AppendAllText(Path.Combine(Dir, $"{DateTime.Now:yyyy-MM-dd}.jsonl"),
                    JsonSerializer.Serialize(new { at = DateTime.Now.ToString("HH:mm:ss.fff"), kind, data }) + "\n");
            }
        }
        catch (IOException) { }
    }
    public static void Trim()
    {
        try { foreach (var f in Directory.EnumerateFiles(Dir, "*.jsonl")) if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)) File.Delete(f); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
