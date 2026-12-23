using System.Diagnostics;
using FreeFall;

/// <summary>Speaks into files with the Windows voice, never out loud, and checks what FreeFall hears. Gets the 60 MB speech model once.</summary>
public sealed class VoiceTests
{
    static readonly string Cache = Path.Combine(Path.GetTempPath(), "freefall-test-speech");

    static float[] Speak(string text, int rate = 0)
    {
        Directory.CreateDirectory(Cache);
        var wav = Path.Combine(Cache, Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(text + rate)))[..12] + ".wav");
        if (!File.Exists(wav))
        {
            var s = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "-NoProfile", "-Command", $"Add-Type -AssemblyName System.Speech; $v = New-Object System.Speech.Synthesis.SpeechSynthesizer; $v.Rate = {rate}; $v.SetOutputToWaveFile('{wav}', (New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo 16000, 'Sixteen', 'Mono')); $v.Speak('{text.Replace("'", "''")}'); $v.Dispose()" }) s.ArgumentList.Add(a);
            Process.Start(s)!.WaitForExit();
        }
        var b = File.ReadAllBytes(wav);
        var o = new float[(b.Length - 46) / 2];
        for (int i = 0; i < o.Length; i++) o[i] = BitConverter.ToInt16(b, 46 + i * 2) / 32768f * 0.5f;
        return o;
    }
    static float[] Noise(double seconds, double level, int seed = 1) { var r = new Random(seed); return [.. Enumerable.Range(0, (int)(seconds * 16000)).Select(_ => (float)((r.NextDouble() * 2 - 1) * level))]; }
    static float[] Mix(float[] a, double level) { var n = Noise(a.Length / 16000.0, level, 7); return [.. a.Select((x, i) => x + n[i % n.Length])]; }
    static List<float[]> Find(params float[][] parts) { var f = new PhraseFinder(); var o = new List<float[]>(); f.Phrase += o.Add; foreach (var p in parts) for (int i = 0; i < p.Length; i += 480) f.Feed(p.AsSpan(i, Math.Min(480, p.Length - i))); return o; }
    static async Task<Voice> Ready(Settings? s = null)
    {
        Settings.DataDir = Cache;
        var v = new Voice(s ?? new());
        try { await v.Fetch(); } catch (ToolError e) { Assert.Skip(e.Message); }
        return v;
    }

    [Theory] [InlineData(0.002)] [InlineData(0.01)] [InlineData(0.03)]
    public async Task Hears_each_request_through_room_noise(double noise)
    {
        string[] said = ["Open the downloads folder and sort it by size", "Turn on express delivery", "Stop"];
        var parts = new List<float[]> { Noise(2, noise) };
        foreach (var s in said) { parts.Add(Mix(Speak(s), noise)); parts.Add(Noise(1.4, noise)); }
        var found = Find([.. parts]);
        Assert.Equal(said.Length, found.Count);
        using var v = await Ready();
        for (int i = 0; i < said.Length; i++) Assert.Equal(Plain(said[i]), Plain(await v.Transcribe(found[i])));
        Assert.True(Voice.IsStop(await v.Transcribe(found[2])));
    }
    static string Plain(string s) => new([.. s.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == ' ')]);

    [Fact] public async Task Is_quick_enough_to_talk_to()
    {
        using var v = await Ready();
        var s = Speak("Open the downloads folder and sort it by size");
        await v.Transcribe(s);
        var w = Stopwatch.StartNew(); for (int i = 0; i < 3; i++) await v.Transcribe(s);
        TestContext.Current.SendDiagnosticMessage($"Speech to text: {w.ElapsedMilliseconds / 3} ms for {s.Length / 16000.0:0.0} s of speech");
        Console.WriteLine($"Speech to text: {w.ElapsedMilliseconds / 3} ms for {s.Length / 16000.0:0.0} s of speech");
        Assert.InRange(w.ElapsedMilliseconds / 3, 1, 1500);
    }

    [Fact] public async Task Ignores_noise_clicks_and_silence()
    {
        Assert.Empty(Find(Noise(12, 0.01)));
        var click = Noise(0.05, 0.6); Assert.Empty(Find(Noise(2, 0.003), click, Noise(2, 0.003), click, Noise(2, 0.003)));
        using var v = await Ready();
        foreach (var level in new[] { 0.0, 0.01, 0.1 }) Assert.Equal("", await v.Transcribe(Noise(2, level)));
    }

    [Fact] public void Adjusts_when_a_fan_starts()
    {
        var found = Find(Noise(3, 0.002), Noise(25, 0.02), Mix(Speak("Turn on express delivery"), 0.02), Noise(1.5, 0.02));
        Assert.InRange(found.Count, 1, 3);
        Assert.InRange(found[^1].Length / 16000.0, 1, 3.5);
    }
}
