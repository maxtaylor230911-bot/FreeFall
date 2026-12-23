using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreeFall;

/// <summary>
/// The local endpoint the claude process calls tools on. It listens on this PC only,
/// and every request must carry a key made fresh each time FreeFall starts.
/// </summary>
public sealed class McpServer(Func<string, JsonElement, CancellationToken, Task<ToolReply>> call) : IDisposable
{
    readonly HttpListener _http = new();
    public string Key { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    public int Port { get; private set; }

    public void Start()
    {
        for (int attempt = 0; ; attempt++)
        {
            using (var probe = new TcpListener(IPAddress.Loopback, 0)) { probe.Start(); Port = ((IPEndPoint)probe.LocalEndpoint).Port; }
            _http.Prefixes.Clear();
            _http.Prefixes.Add($"http://localhost:{Port}/");
            try { _http.Start(); break; } catch (HttpListenerException) when (attempt < 5) { }
        }
        _ = Task.Run(Loop);
    }

    async Task Loop()
    {
        while (_http.IsListening)
        {
            HttpListenerContext c;
            try { c = await _http.GetContextAsync(); } catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            _ = Task.Run(() => Serve(c));
        }
    }

    async Task Serve(HttpListenerContext c)
    {
        try
        {
            var given = Encoding.UTF8.GetBytes(c.Request.Headers["Authorization"] ?? "");
            if (!CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes("Bearer " + Key)) || c.Request.Headers["Origin"] is not null) { c.Response.StatusCode = 401; c.Response.Close(); return; }
            if (c.Request.HttpMethod != "POST") { c.Response.StatusCode = 405; c.Response.Close(); return; }
            var body = await JsonDocument.ParseAsync(c.Request.InputStream);
            var answer = await Answer(body.RootElement);
            if (answer is null) { c.Response.StatusCode = 202; c.Response.Close(); return; }
            var bytes = Encoding.UTF8.GetBytes(answer.ToJsonString());
            c.Response.ContentType = "application/json";
            c.Response.ContentLength64 = bytes.Length;
            await c.Response.OutputStream.WriteAsync(bytes);
            c.Response.Close();
        }
        catch (JsonException) { try { c.Response.StatusCode = 400; c.Response.Close(); } catch (ObjectDisposedException) { } }
        catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or System.IO.IOException) { }
    }

    public async Task<JsonNode?> Answer(JsonElement m)
    {
        if (!m.TryGetProperty("id", out var id)) return null;
        var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()) };
        var p = m.TryGetProperty("params", out var v) ? v : default;
        switch (m.GetProperty("method").GetString())
        {
            case "initialize":
                reply["result"] = new JsonObject
                {
                    ["protocolVersion"] = p.TryGetProperty("protocolVersion", out var pv) ? pv.GetString() : "2025-06-18",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() }, ["serverInfo"] = new JsonObject { ["name"] = "freefall", ["version"] = "0.1.0" }
                };
                break;
            case "ping": reply["result"] = new JsonObject(); break;
            case "tools/list": reply["result"] = new JsonObject { ["tools"] = JsonNode.Parse(ToolBox.Definitions) }; break;
            case "tools/call":
                ToolReply r;
                try
                {
                    var args = p.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Object ? a : JsonDocument.Parse("{}").RootElement;
                    r = await call(p.GetProperty("name").GetString()!, args, CancellationToken.None);
                }
                catch (OperationCanceledException) { r = new("The user pressed Stop.", IsError: true); }
                catch (Exception e) { ActionLog.Write("crash", e.ToString()); r = new($"FreeFall hit an internal problem: {e.Message}", IsError: true); }
                var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = r.Text.Length > 0 ? r.Text : "Done." });
                if (r.Image is { } shot) content.Add(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(shot.Jpeg), ["mimeType"] = "image/jpeg" });
                reply["result"] = new JsonObject { ["content"] = content, ["isError"] = r.IsError };
                break;
            default: reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" }; break;
        }
        return reply;
    }

    public void Dispose() { try { _http.Stop(); _http.Close(); } catch (ObjectDisposedException) { } }
}
