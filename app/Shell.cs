using System.Diagnostics;
using System.IO;
using System.Text;

namespace FreeFall;

public static class Shell
{
    public static async Task<string> Run(string command, string? folder, int timeoutSeconds, CancellationToken ct)
    {
        var script = "$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false); $OutputEncoding=[Text.UTF8Encoding]::new($false);\n"
            + "& {\n" + command + "\n} 2>&1 | Out-String -Width 200 -Stream | ForEach-Object { $_.TrimEnd() }\nif ($LASTEXITCODE) { exit $LASTEXITCODE }";
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = folder is { Length: > 0 } ? folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        };
        if (!Directory.Exists(start.WorkingDirectory)) throw new ToolError($"There is no folder {start.WorkingDirectory}.");
        foreach (var a in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-OutputFormat", "Text", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script)) }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        p.StandardInput.Close();
        var output = new StringBuilder();
        void Take(object _, DataReceivedEventArgs e) { if (e.Data is not null) lock (output) if (output.Length < 400_000) output.AppendLine(e.Data); }
        p.OutputDataReceived += Take; p.ErrorDataReceived += Take;
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 1, 900)));
        var timedOut = false;
        try { await p.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch (InvalidOperationException) { }
            ct.ThrowIfCancellationRequested();
            timedOut = true;
        }
        string text;
        lock (output) text = output.ToString().Trim();
        text = Text.ClipBlock(text, 12_000);
        if (timedOut) return $"{text}\n[stopped after {timeoutSeconds}s]".Trim();
        return p.ExitCode == 0 ? (text.Length > 0 ? text : "[done, no output]") : $"{text}\n[exit code {p.ExitCode}]".Trim();
    }
}

public static class Files
{
    public static string BackupDir => Path.Combine(Settings.DataDir, "backups");

    public static string Full(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ToolError("No path was given.");
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (path == "~" || path.StartsWith("~\\") || path.StartsWith("~/")) path = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + path[1..];
        if (!Path.IsPathFullyQualified(path)) path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path);
        return Path.GetFullPath(path);
    }

    /// <summary>What needs approval about a file operation, or null.</summary>
    public static Risk? Judge(string op, string path, string? to)
    {
        if (op is "read" && RiskRules.IsSecret(path)) return RiskRules.Secret;
        if (op is "read" or "list") return null;
        if (path.StartsWith(@"\\") || to?.StartsWith(@"\\") == true) return RiskRules.Network;
        if (RiskRules.IsProtected(path) || (to is not null && RiskRules.IsProtected(to))) return RiskRules.System;
        if (RiskRules.IsSecret(path) || (to is not null && RiskRules.IsSecret(to))) return RiskRules.Secret;
        return op switch
        {
            // USB sticks and network drives have no Recycle Bin: deleting there is final.
            "recycle" => HasRecycleBin(path) ? RiskRules.Recycle : RiskRules.Delete,
            "write" or "replace" or "append" when File.Exists(path) => RiskRules.Overwrite,
            "copy" or "move" when to is not null && File.Exists(to) => RiskRules.Overwrite,
            _ => null
        };
    }

    static bool HasRecycleBin(string path)
    {
        try { return new DriveInfo(Path.GetPathRoot(path)!).DriveType == DriveType.Fixed; } catch (ArgumentException) { return false; }
    }

    /// <summary>Where a copy or move really lands: inside "to" when that is an existing folder.</summary>
    public static string Destination(string path, string to) =>
        Directory.Exists(to) ? Path.Combine(to, Path.GetFileName(path.TrimEnd('\\'))) : to;

    public static string Backup(string path)
    {
        Directory.CreateDirectory(BackupDir);
        foreach (var f in Directory.EnumerateFiles(BackupDir)) try { if (File.GetCreationTime(f) < DateTime.Now.AddDays(-14)) File.Delete(f); } catch (IOException) { }
        var copy = Path.Combine(BackupDir, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Path.GetFileName(path)}");
        File.Copy(path, copy);
        File.SetCreationTime(copy, DateTime.Now);
        return copy;
    }

    public static string Do(string op, string path, string? to, string? text, string? find, int from, int lines)
    {
        try
        {
            switch (op)
            {
                case "read":
                    if (Directory.Exists(path)) goto case "list";
                    var info = new FileInfo(path);
                    if (!info.Exists) throw new ToolError($"There is no file {path}.");
                    if (info.Length > 30_000_000) throw new ToolError("That file is too large to read whole. Use the shell tool to pick out part of it.");
                    var all = File.ReadAllLines(path);
                    if (all.Take(50).Any(l => l.Contains('\0'))) throw new ToolError("That is not a text file.");
                    var part = all.Skip(Math.Max(0, from - 1)).Take(lines <= 0 ? 600 : lines).ToArray();
                    return Text.ClipBlock(string.Join('\n', part), 40_000) + (part.Length < all.Length ? $"\n[{part.Length} of {all.Length} lines]" : "");
                case "list":
                    if (!Directory.Exists(path)) throw new ToolError($"There is no folder {path}.");
                    var items = new DirectoryInfo(path).EnumerateFileSystemInfos().OrderBy(i => i is FileInfo).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
                    return string.Join('\n', items.Take(300).Select(i => i is FileInfo f ? $"{f.Name}  {Size(f.Length)}  {f.LastWriteTime:yyyy-MM-dd HH:mm}" : i.Name + "\\")) + (items.Count > 300 ? $"\n[{items.Count - 300} more]" : items.Count == 0 ? "[empty]" : "");
                case "write":
                    if (text is null) throw new ToolError("write needs text.");
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    var saved = File.Exists(path) ? $" The old version is in {Backup(path)}." : "";
                    File.WriteAllText(path, text);
                    return $"Wrote {path}.{saved}";
                case "append":
                    if (text is null) throw new ToolError("append needs text.");
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    if (File.Exists(path)) Backup(path);
                    File.AppendAllText(path, text);
                    return $"Added to {path}.";
                case "replace":
                    if (string.IsNullOrEmpty(find) || text is null) throw new ToolError("replace needs find and text.");
                    if (!File.Exists(path)) throw new ToolError($"There is no file {path}.");
                    var old = File.ReadAllText(path);
                    var hits = old.Split(find).Length - 1;
                    if (hits == 0) throw new ToolError("That text is not in the file.");
                    var kept = Backup(path);
                    File.WriteAllText(path, old.Replace(find, text));
                    return $"Replaced {hits} place{(hits == 1 ? "" : "s")} in {path}. The old version is in {kept}.";
                case "mkdir": Directory.CreateDirectory(path); return $"Created {path}.";
                case "copy" or "move":
                    if (to is null) throw new ToolError($"{op} needs to.");
                    if (File.Exists(path))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                        if (string.Equals(path, to, StringComparison.OrdinalIgnoreCase)) throw new ToolError("The source and destination are the same file.");
                        if (File.Exists(to)) Backup(to);
                        if (op == "copy") File.Copy(path, to, true); else File.Move(path, to, true);
                    }
                    else if (Directory.Exists(path))
                    {
                        if (Directory.Exists(to)) throw new ToolError($"There is already a folder at {to}.");
                        if (to.StartsWith(path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) throw new ToolError("A folder can't go inside itself.");
                        if (op == "copy") Microsoft.VisualBasic.FileIO.FileSystem.CopyDirectory(path, to); else Microsoft.VisualBasic.FileIO.FileSystem.MoveDirectory(path, to);
                    }
                    else throw new ToolError($"There is nothing at {path}.");
                    return $"{(op == "copy" ? "Copied" : "Moved")} {path} to {to}.";
                case "recycle":
                    var bin = Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin;
                    var quiet = Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs;
                    if (File.Exists(path)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, quiet, bin);
                    else if (Directory.Exists(path)) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, quiet, bin);
                    else throw new ToolError($"There is nothing at {path}.");
                    return $"Moved {path} to the Recycle Bin.";
                default: throw new ToolError($"Unknown file operation \"{op}\".");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or OperationCanceledException) { throw new ToolError(e.Message); }
    }

    static string Size(long n) => n < 1024 ? $"{n} B" : n < 1 << 20 ? $"{n / 1024.0:0.#} KB" : n < 1 << 30 ? $"{n / 1048576.0:0.#} MB" : $"{n / 1073741824.0:0.##} GB";
}
