using System.Diagnostics;
using System.Text.Json.Nodes;

namespace FreeFall;

public static class Program
{
    const string Help = """
        FreeFall: control your PC by voice or text, through Claude Code.

          FreeFall                 start, or bring up the bar
          FreeFall open            the same, then return
          FreeFall say <request>   do something
          FreeFall stop            stop the current task
          FreeFall settings        open settings
          FreeFall state           print what it is doing, as JSON
          FreeFall follow          print each change of state, as JSON lines
          FreeFall quit            close it
        """;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0) Native.UseCallersConsole();
        var client = Take(ref args, "--client") ?? "";
        var verb = args.FirstOrDefault()?.ToLowerInvariant();
        switch (verb)
        {
            case null or "--hidden": break;
            case "help" or "--help" or "-h" or "/?": Console.Out.WriteLine(Help); return 0;
            case "--version": Console.Out.WriteLine(typeof(Program).Assembly.GetName().Version!.ToString(3)); return 0;
            case "follow": Native.ExitWithParent(); Ipc.Follow(client, Console.Out).GetAwaiter().GetResult(); return 0;
            case "open" or "toggle" or "say" or "stop" or "settings" or "state" or "quit":
                var cmd = new JsonObject { ["cmd"] = verb, ["client"] = client };
                if (verb == "say")
                {
                    var text = string.Join(' ', args.Skip(1)).Trim();
                    if (text.Length == 0) { Console.Error.WriteLine("Say what to do: FreeFall say open my downloads folder"); return 2; }
                    cmd["text"] = text;
                }
                var answer = Ipc.Send(cmd).GetAwaiter().GetResult();
                if (answer is null && verb is "stop" or "quit") { Console.Out.WriteLine("{\"state\":\"off\"}"); return 0; }
                if (answer is null && verb == "state") { Console.Out.WriteLine("{\"state\":\"off\"}"); return 0; }
                if (answer is null)
                {
                    // Not running yet: start it on its own, so it outlives whoever called.
                    Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--hidden") { UseShellExecute = true, WorkingDirectory = AppContext.BaseDirectory })?.Dispose();
                    for (int i = 0; i < 40 && answer is null; i++) answer = Ipc.Send(cmd, 500).GetAwaiter().GetResult();
                }
                Console.Out.WriteLine(answer ?? "{\"ok\":false,\"error\":\"FreeFall did not start\"}");
                return answer is null ? 1 : 0;
            default: Console.Error.WriteLine($"Unknown command \"{verb}\".\n\n{Help}"); return 2;
        }

        return Show(verb);
    }

    // Kept apart so that the small commands above never load the interface.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static int Show(string? verb)
    {
        using var only = new Mutex(true, @"Local\FreeFall-" + Settings.DataDir.Replace('\\', '_'), out var first);
        if (!first) { Ipc.Send(new JsonObject { ["cmd"] = "open" }, 3000).GetAwaiter().GetResult(); return 0; }
        var app = new App();
        app.Startup += (_, _) => app.Boot(hidden: verb == "--hidden");
        return app.Run();
    }

    static string? Take(ref string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        if (i < 0 || i + 1 >= args.Length) return null;
        var v = args[i + 1];
        args = [.. args[..i], .. args[(i + 2)..]];
        return v;
    }
}
