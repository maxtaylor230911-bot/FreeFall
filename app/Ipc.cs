using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreeFall;

/// <summary>
/// How the terminal button and the command line talk to the running app: JSON lines on a pipe
/// only your own account can open. Approvals are deliberately not available here.
/// </summary>
public static class Ipc
{
    static string PipeName => "FreeFall-" + Environment.UserName + (Environment.GetEnvironmentVariable("FREEFALL_DATA") is { Length: > 0 } d ? "-" + Stable(d) : "");
    static int Stable(string s) { int h = 17; foreach (var c in s) h = unchecked(h * 31 + c); return h & 0x7FFFFFF; }

    public static async Task Serve(Func<JsonElement, StreamWriter, CancellationToken, Task> handle, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try { await pipe.WaitForConnectionAsync(ct); }
            catch (OperationCanceledException) { pipe.Dispose(); return; }
            catch (IOException) { pipe.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try
                {
                    using (pipe)
                    {
                        using var r = new StreamReader(pipe, new UTF8Encoding(false), leaveOpen: true);
                        await using var w = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                        while (await r.ReadLineAsync(ct) is { } line)
                        {
                            using var doc = JsonDocument.Parse(line);
                            await handle(doc.RootElement.Clone(), w, ct);
                        }
                    }
                }
                catch (Exception e) when (e is IOException or JsonException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { }
            }, ct);
        }
    }

    static bool Exists() { try { return Directory.EnumerateFiles(@"\\.\pipe\", PipeName).Any(); } catch (IOException) { return true; } }

    static async Task<NamedPipeClientStream?> Connect(int ms)
    {
        // Waiting for a pipe that is not there would spin, so look first.
        for (var end = Environment.TickCount64 + ms; !Exists(); ) { if (Environment.TickCount64 > end) return null; await Task.Delay(40); }
        var c = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try { await c.ConnectAsync(ms); return c; }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { c.Dispose(); return null; }
    }

    public static async Task<string?> Send(JsonObject cmd, int ms = 400)
    {
        using var c = await Connect(ms);
        if (c is null) return null;
        try
        {
            await c.WriteAsync(Encoding.UTF8.GetBytes(cmd.ToJsonString() + "\n"));
            using var r = new StreamReader(c, Encoding.UTF8);
            return await r.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception e) when (e is IOException or TimeoutException) { return null; }
    }

    /// <summary>Prints the app's state as it changes, for the terminal button. Reconnects when the app restarts.</summary>
    public static async Task Follow(string client, TextWriter o)
    {
        var last = "";
        while (true)
        {
            using (var c = await Connect(0))
                if (c is not null)
                    try
                    {
                        await c.WriteAsync(Encoding.UTF8.GetBytes(new JsonObject { ["cmd"] = "follow", ["client"] = client }.ToJsonString() + "\n"));
                        using var r = new StreamReader(c, Encoding.UTF8);
                        while (await r.ReadLineAsync() is { } line) { last = line; await o.WriteLineAsync(line); await o.FlushAsync(); }
                    }
                    catch (IOException) { }
            if (last != "off") { last = "off"; await o.WriteLineAsync("{\"state\":\"off\"}"); await o.FlushAsync(); }
            await Task.Delay(1200);
        }
    }
}
