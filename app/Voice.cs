using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using Whisper.net;

namespace FreeFall;

/// <summary>Finds where phrases start and end. Fed 16 kHz mono samples; adapts to the room's noise.</summary>
public sealed class PhraseFinder
{
    const int Rate = 16000, Frame = 480;               // 30 ms
    const int EndFrames = 21, MaxFrames = 600;          // about 0.65 s of quiet ends a phrase; 18 s is the longest
    const int Memory = 130;                             // the noise level is judged over the last 4 s
    readonly List<float> _phrase = [];
    readonly Queue<float[]> _before = new();
    readonly Queue<double> _levels = new();
    readonly float[] _frame = new float[Frame];
    readonly double[] _z = new double[4];
    double _e1, _e2;
    int _fill, _loud, _quiet, _frames;
    bool _in;

    public event Action<float[]>? Phrase;
    public event Action? Started;
    public double Level { get; private set; }
    public bool Speaking => _in;

    public void Feed(ReadOnlySpan<float> s)
    {
        foreach (var x in s) { _frame[_fill++] = x; if (_fill == Frame) { _fill = 0; Step((float[])_frame.Clone()); } }
    }

    /// <summary>Energy between about 200 Hz and 3.5 kHz, where voices are and hum and hiss mostly are not.</summary>
    double Energy(float[] f)
    {
        // Two second-order Butterworth filters at 16 kHz.
        double sum = 0;
        foreach (var x in f)
        {
            var h = 0.94598 * x + _z[0]; _z[0] = -1.89196 * x + 1.88903 * h + _z[1]; _z[1] = 0.94598 * x - 0.89487 * h;
            var l = 0.23764 * h + _z[2]; _z[2] = 0.47528 * h + 0.2304 * l + _z[3]; _z[3] = 0.23764 * h - 0.18097 * l;
            sum += l * l;
        }
        return sum / f.Length;
    }

    void Step(float[] f)
    {
        var e = Energy(f);
        var db = 10 * Math.Log10((e + _e1 + _e2) / 3 + 1e-9);
        _e2 = _e1; _e1 = e;
        _levels.Enqueue(db); if (_levels.Count > Memory) _levels.Dequeue();
        // Even fast speech has gaps, so the quietest moments show the room rather than the voice.
        var floor = _levels.Order().ElementAt(_levels.Count / 12);
        Level = Math.Clamp((db - floor) / 30, 0, 1);
        var loud = db > Math.Max(floor + (_in ? 4.5 : 7), -55);
        if (!_in)
        {
            _before.Enqueue(f); if (_before.Count > 12) _before.Dequeue();
            _loud = loud ? _loud + 1 : 0;
            if (_loud < 3) return;
            _in = true; _quiet = 0; _frames = 0; _phrase.Clear();
            foreach (var b in _before) _phrase.AddRange(b);
            _before.Clear();
            Started?.Invoke();
            return;
        }
        _phrase.AddRange(f); _frames++;
        _quiet = loud ? 0 : _quiet + 1;
        if (_quiet >= EndFrames || _frames >= MaxFrames) Finish();
    }

    /// <summary>Ends the phrase now, for push to talk.</summary>
    public void Finish()
    {
        if (!_in) return;
        _in = false; _loud = 0;
        var spoken = (_frames - _quiet) * Frame / (double)Rate;
        if (spoken >= 0.09) Phrase?.Invoke([.. _phrase]);
        _phrase.Clear();
    }

    public void Clear() { _in = false; _levels.Clear(); _e1 = _e2 = 0; _loud = 0; _fill = 0; _phrase.Clear(); _before.Clear(); }
}

/// <summary>Listens and transcribes on this PC. No audio is saved or sent anywhere.</summary>
public sealed class Voice(Settings settings) : IDisposable
{
    public sealed record Model(string File, long Size, string Sha256);
    public static Model Pick(Settings s) => (s.SpeechModel, s.EnglishOnly) switch
    {
        ("accurate", true) => new("ggml-small.en-q5_1.bin", 190098681, "bfdff4894dcb76bbf647d56263ea2a96645423f1669176f4844a1bf8e478ad30"),
        ("accurate", false) => new("ggml-small-q5_1.bin", 190085487, "ae85e4a935d7a567bd102fe55afc16bb595bdb618e11b2fc7591bc08120411bb"),
        (_, true) => new("ggml-base.en-q5_1.bin", 59721011, "4baf70dd0d7c4247ba2b81fafd9c01005ac77c2f9ef064e00dcf195d0e2fdd2f"),
        _ => new("ggml-base-q5_1.bin", 59707625, "422f1ae452ade6f30a004d7e5c6a43195e4433bc370bf23fac9cc591f01a8898")
    };

    static string Dir => Path.Combine(Settings.DataDir, "models");
    readonly PhraseFinder _finder = new();
    readonly SemaphoreSlim _one = new(1);
    WhisperFactory? _factory;
    WhisperProcessor? _whisper, _short;
    string _loaded = "";
    WasapiCapture? _mic;
    float _carry; int _carryN; double _phase;
    bool _wired;
    long _lastHeard;

    public bool Listening { get; private set; }
    public double Level => Listening ? _finder.Level : 0;
    public bool Speaking => Listening && _finder.Speaking;
    public event Action<string>? Heard;
    public event Action<string>? Note;      // progress and problems, empty to clear
    public event Action? Changed;

    public static bool HasModel(Settings s) => File.Exists(Path.Combine(Dir, Pick(s).File));

    public async Task<string> Fetch(CancellationToken ct = default)
    {
        var m = Pick(settings);
        var path = Path.Combine(Dir, m.File);
        if (File.Exists(path) && new FileInfo(path).Length == m.Size) return path;
        Directory.CreateDirectory(Dir);
        var part = path + ".part";
        try
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("FreeFall/0.1");
            using var r = await http.GetAsync($"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/{m.File}", HttpCompletionOption.ResponseHeadersRead, ct);
            r.EnsureSuccessStatusCode();
            await using (var from = await r.Content.ReadAsStreamAsync(ct))
            await using (var to = File.Create(part))
            {
                var buf = new byte[1 << 17]; long got = 0; var shown = -1; int n;
                while ((n = await from.ReadAsync(buf, ct)) > 0)
                {
                    await to.WriteAsync(buf.AsMemory(0, n), ct); got += n;
                    var pc = (int)(got * 100 / m.Size);
                    if (pc != shown) { shown = pc; Note?.Invoke($"Getting the speech model, one time only: {pc}% of {m.Size / 1_000_000} MB"); }
                }
            }
            await using (var check = File.OpenRead(part))
                if (Convert.ToHexString(await SHA256.HashDataAsync(check, ct)) != m.Sha256.ToUpperInvariant()) throw new ToolError("The speech model download was damaged. Try again.");
            File.Move(part, path, true);
            Note?.Invoke("");
            return path;
        }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw new ToolError("The speech model could not be downloaded: " + e.Message); }
        finally { try { File.Delete(part); } catch (IOException) { } }
    }

    async Task Load()
    {
        var path = await Fetch();
        await _one.WaitAsync();
        try
        {
            var key = path + settings.EnglishOnly;
            if (_loaded == key) return;
            if (_whisper is not null) await _whisper.DisposeAsync();
            if (_short is not null) await _short.DisposeAsync();
            _factory?.Dispose();
            await Task.Run(() =>
            {
                _factory = WhisperFactory.FromPath(path);
                WhisperProcessor Make(int span)
                {
                    var b = _factory.CreateBuilder().WithThreads(Math.Clamp(Environment.ProcessorCount / 2, 2, 8)).WithSingleSegment().WithNoContext();
                    if (span > 0) b = b.WithAudioContextSize(span);
                    return (settings.EnglishOnly ? b.WithLanguage("en") : b.WithLanguageDetection()).Build();
                }
                _whisper = Make(0);
                _short = Make(640); // looks at 12.8 s instead of 30, which is more than twice as quick
            });
            _loaded = key;
        }
        finally { _one.Release(); }
    }

    public async Task Start()
    {
        if (Listening) return;
        await Load();
        if (!_wired) { _wired = true; _finder.Phrase += p => _ = Task.Run(() => OnPhrase(p)); }
        try
        {
            using var list = new MMDeviceEnumerator();
            MMDevice? dev = null;
            if (settings.Microphone.Length > 0) dev = list.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).FirstOrDefault(d => d.FriendlyName == settings.Microphone);
            dev ??= list.HasDefaultAudioEndpoint(DataFlow.Capture, Role.Communications) ? list.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications) : throw new ToolError("No microphone was found.");
            _finder.Clear(); _carry = 0; _carryN = 0; _phase = 0;
            _mic = new WasapiCapture(dev, true, 30);
            _mic.DataAvailable += (_, e) => _finder.Feed(To16k(e.Buffer.AsSpan(0, e.BytesRecorded), _mic.WaveFormat));
            _mic.RecordingStopped += (_, e) => { if (e.Exception is not null) { Listening = false; Note?.Invoke("The microphone stopped: " + e.Exception.Message); Changed?.Invoke(); } };
            _mic.StartRecording();
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidOperationException)
        { _mic?.Dispose(); _mic = null; throw new ToolError(e is UnauthorizedAccessException ? "Windows is blocking the microphone. Allow it in Settings > Privacy & security > Microphone." : "The microphone could not be opened: " + e.Message); }
        Listening = true; _lastHeard = Environment.TickCount64;
        Changed?.Invoke();
        _ = Task.Run(async () =>
        {
            // An open microphone left alone mutes itself.
            while (Listening) { await Task.Delay(5000); if (Listening && settings.MicMode == "open" && Environment.TickCount64 - _lastHeard > 600_000) { Stop(); Note?.Invoke("Muted after 10 minutes of quiet."); } }
        });
    }

    public void Stop()
    {
        if (!Listening) return;
        Listening = false;
        _finder.Finish();
        var m = _mic; _mic = null;
        try { m?.StopRecording(); m?.Dispose(); } catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException) { }
        Changed?.Invoke();
    }

    /// <summary>Mixes to mono and averages down to 16 kHz.</summary>
    internal float[] To16k(ReadOnlySpan<byte> b, WaveFormat f)
    {
        int ch = f.Channels, size = f.BitsPerSample / 8, n = b.Length / (size * ch);
        var step = f.SampleRate / 16000.0;
        var o = new List<float>((int)(n / step) + 2);
        var isFloat = f.Encoding == WaveFormatEncoding.IeeeFloat || (f is WaveFormatExtensible x && x.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
        for (int i = 0; i < n; i++)
        {
            float s = 0;
            for (int c = 0; c < ch; c++)
            {
                var p = b.Slice((i * ch + c) * size, size);
                s += isFloat ? BitConverter.ToSingle(p) : size switch { 2 => BitConverter.ToInt16(p) / 32768f, 3 => ((p[0] << 8 | p[1] << 16 | p[2] << 24) >> 8) / 8388608f, 4 => BitConverter.ToInt32(p) / 2147483648f, _ => 0 };
            }
            _carry += s / ch; _carryN++; _phase++;
            if (_phase >= step) { o.Add(_carry / _carryN); _carry = 0; _carryN = 0; _phase -= step; }
        }
        return [.. o];
    }

    async Task OnPhrase(float[] samples)
    {
        try
        {
            var text = await Transcribe(samples);
            if (text.Length == 0) return;
            _lastHeard = Environment.TickCount64;
            Heard?.Invoke(text);
        }
        catch (Exception e) { ActionLog.Write("crash", e.ToString()); Note?.Invoke("That phrase could not be transcribed."); }
    }

    public async Task<string> Transcribe(float[] samples)
    {
        await Load();
        // Whisper needs at least a second to work with.
        if (samples.Length < 17600) Array.Resize(ref samples, 17600);
        await _one.WaitAsync();
        try
        {
            var s = "";
            await foreach (var seg in (samples.Length < 10 * 16000 ? _short : _whisper)!.ProcessAsync(samples)) s += seg.Text;
            return Clean(s);
        }
        finally { _one.Release(); }
    }

    /// <summary>Drops the things Whisper invents for noise.</summary>
    public static string Clean(string s)
    {
        s = Regex.Replace(s, @"[\[(*♪][^\])*♪]*[\])*♪]", "").Trim();
        s = Regex.Replace(s, @"\s+", " ");
        if (!s.Any(char.IsLetterOrDigit)) return "";
        return Regex.IsMatch(s, @"^(you|thank you( so much)?( for watching)?|thanks( for watching)?|bye( bye)?|uh+|um+|hmm+|mm+|oh|so|the|i|please subscribe|subtitles by .*)[.!?, ]*$", RegexOptions.IgnoreCase) ? "" : s;
    }

    public static bool IsStop(string s) => Regex.IsMatch(s.Trim(), @"^((ok(ay)?|no|please|free ?fall|hey)[, ]+)*(stop|cancel|stop (it|that|now|everything|free ?fall)|cancel (that|it)|abort)([, ]+(stop|please|free ?fall|now))*[.! ]*$", RegexOptions.IgnoreCase);
    public static bool IsNo(string s) => Regex.IsMatch(s.Trim(), @"^(no|nope|don['’]?t|do not|cancel|stop|wait|deny)\b", RegexOptions.IgnoreCase);

    public static string[] Microphones()
    {
        try { using var l = new MMDeviceEnumerator(); return [.. l.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active).Select(d => d.FriendlyName)]; }
        catch (System.Runtime.InteropServices.COMException) { return []; }
    }

    public void Dispose() { Stop(); _whisper?.Dispose(); _short?.Dispose(); _factory?.Dispose(); }
}
