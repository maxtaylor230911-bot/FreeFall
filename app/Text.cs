namespace FreeFall;

/// <summary>A failure the model should read and act on, not a crash.</summary>
public sealed class ToolError(string message) : Exception(message);

public static class Text
{
    public static string Clip(string s, int max)
    {
        s = s.ReplaceLineEndings(" ").Trim();
        return s.Length <= max ? s : s[..(max - 1)] + "…";
    }

    public static string ClipBlock(string s, int max) =>
        s.Length <= max ? s : s[..(max * 2 / 3)] + $"\n… {s.Length - max} characters left out …\n" + s[^(max / 3)..];
}
