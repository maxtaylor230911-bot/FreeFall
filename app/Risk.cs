using System.IO;
using System.Text.RegularExpressions;

namespace FreeFall;

/// <param name="Repeatable">Whether "Allow similar" may be offered. Never for money, deletion, installs or commands.</param>
public sealed record Risk(string Category, string Title, string Could, bool Undoable, bool Repeatable);

/// <summary>
/// Decides, in plain code, which actions need your approval. The model cannot talk its way past this:
/// it can ask for approval more often than these rules do, never less.
/// </summary>
public static partial class RiskRules
{
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static readonly Risk Pay = new("pay", "Spend or move money?", "Money may leave your account, and a refund may not be possible.", false, false);
    public static readonly Risk Delete = new("delete", "Delete or discard this?", "The items or unsaved work may be lost for good.", false, false);
    public static readonly Risk Send = new("send", "Send or publish this?", "Other people will be able to see it, and it may not be possible to take it back.", false, true);
    public static readonly Risk Install = new("install", "Install, remove or run software?", "Software you run can change settings, read your files or use your internet connection.", false, false);
    public static readonly Risk System = new("system", "Change a system setting?", "This may affect how your PC behaves, close open apps or interrupt your work.", true, false);
    public static readonly Risk Permission = new("permission", "Give permission or agree?", "An app or website may gain access to your data, or you may be bound by its terms.", false, false);
    public static readonly Risk SignOut = new("signout", "Sign out?", "You will need your password to sign in again.", true, true);
    public static readonly Risk Overwrite = new("overwrite", "Overwrite an existing file?", "The current contents are replaced. FreeFall keeps a backup copy for 14 days.", true, true);
    public static readonly Risk Recycle = new("recycle", "Move this to the Recycle Bin?", "Apps that use it may stop working until it is restored.", true, true);
    public static readonly Risk Secret = new("secret", "Read a private file?", "It may hold passwords or keys, which would be sent to Claude to be read.", false, false);
    public static readonly Risk Command = new("command", "Run this command?", "It can change files or settings on this PC.", false, false);
    public static readonly Risk Network = new("network", "Connect to the internet or another computer?", "It can download files or send data out from this PC.", false, false);
    public static readonly Risk Close = new("close", "Force an app to close?", "Unsaved work in it will be lost.", false, false);
    public static readonly Risk Declared = new("declared", "Go ahead with this?", "", false, false);
    public static readonly Risk AnyChange = new("change", "Go ahead with this?", "You asked to approve every change.", true, true);

    [GeneratedRegex(@"\b(pay|buy|purchase|donate|check ?out|place (your |my |the )?order|order now|complete (order|purchase)|transfer|send money|place bid|book now|confirm (and pay|payment|order|purchase|booking)|subscribe|start (free )?trial|top up)\b", O)] private static partial Regex PayWords();
    [GeneratedRegex(@"\b(delete|erase|discard|wipe|don['’]?t save|empty (the )?(recycle bin|trash|bin)|clear (all|history|data|browsing data|everything)|remove|move to (trash|bin)|format (disk|drive|volume))\b", O)] private static partial Regex DeleteWords();
    [GeneratedRegex(@"\b(send|post|publish|tweet|submit|upload|send now|post now|go live|broadcast)\b", O)] private static partial Regex SendWords();
    [GeneratedRegex(@"^(reply|comment|share|forward|invite|done|save and close|update)\b", O)] private static partial Regex MaybeSendWords();
    [GeneratedRegex(@"\b(install|uninstall|run anyway|update and restart|reinstall)\b", O)] private static partial Regex InstallWords();
    [GeneratedRegex(@"\b(shut ?down|restart|reboot|factory reset|reset (this )?(pc|settings|all|to default|network)|turn off|disable|deactivate|close account|end task)\b", O)] private static partial Regex SystemWords();
    [GeneratedRegex(@"\b(allow|grant|authori[sz]e|i agree|agree|accept|trust|enable editing|enable content|enable macros)\b", O)] private static partial Regex PermissionWords();
    [GeneratedRegex(@"\b(sign ?out|log ?out|log ?off)\b", O)] private static partial Regex SignOutWords();
    [GeneratedRegex(@"^(yes|ok|okay|continue|confirm|proceed|replace|overwrite|yes to all|i understand|move|skip)\b", O)] private static partial Regex Affirm();
    [GeneratedRegex(@"\b(delete|permanent|erase|overwrite|replace|format|lost|cannot be undone|can['’]t be undone|uninstall|discard|make changes to your device|remove|restart|shut down|send|publish|pay)", O)] private static partial Regex DangerText();
    [GeneratedRegex(@"\b(message|reply|comment|chat|post|tweet|what['’]?s happening|e-?mail|write a|say something|compose)\b", O)] private static partial Regex MessageBox();

    static readonly HashSet<string> ChatApps = new(StringComparer.OrdinalIgnoreCase)
    { "discord", "slack", "teams", "ms-teams", "whatsapp", "whatsapp.root", "telegram", "signal", "messenger", "skype", "zoom", "element", "wechat", "weixin", "line", "viber", "phoneexperiencehost" };
    static readonly HashSet<string> MailApps = new(StringComparer.OrdinalIgnoreCase) { "outlook", "olk", "thunderbird", "hxoutlook", "mailspring" };
    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase) { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen", "librewolf" };
    static readonly HashSet<string> Terminals = new(StringComparer.OrdinalIgnoreCase)
    { "windowsterminal", "cmd", "powershell", "pwsh", "conhost", "openconsole", "wsl", "ubuntu", "putty", "alacritty", "wezterm-gui", "mintty", "tabby", "warp", "powershell_ise", "claude" };

    public static bool IsTerminal(string app, string focusedName = "") => Terminals.Contains(app) || (app.Equals("code", StringComparison.OrdinalIgnoreCase) && focusedName.StartsWith("Terminal", StringComparison.OrdinalIgnoreCase));
    public static bool IsChat(string app) => ChatApps.Contains(app);

    /// <param name="kind">The control type, such as "button".</param>
    /// <param name="hasDraft">Whether the window holds text that has been typed but not sent.</param>
    /// <param name="dialogText">What the dialog says, when the control sits in one.</param>
    public static Risk? Click(string name, string kind, string app, string window, bool hasDraft, string dialogText)
    {
        name = name.Trim();
        if (window.Contains("Windows Security", StringComparison.OrdinalIgnoreCase) || window.StartsWith("Windows Defender", StringComparison.OrdinalIgnoreCase) || window.Contains("User Account Control", StringComparison.OrdinalIgnoreCase))
            if (kind is "checkbox" or "button") return System;
        // Picking a row, tab or tree entry only selects it.
        if (kind is "listitem" or "tab" or "treeitem" or "row" or "textbox" or "document" or "combobox" or "radio" or "slider" or "headeritem") return null;
        if (name.Length == 0 || name.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 7) return null;
        // Links that merely mention a risky word ("How to delete a page") are reading, not doing.
        if (kind is "link" or "text" && name.Split(' ').Length > 3) return null;

        var cookies = Regex.IsMatch(name + " " + dialogText, @"\bcookies?\b", O);
        if (PayWords().IsMatch(name)) return Pay;
        if (InstallWords().IsMatch(name)) return Install;
        if (DeleteWords().IsMatch(name)) return Delete;
        if (SignOutWords().IsMatch(name)) return SignOut;
        if (SystemWords().IsMatch(name)) return System;
        if (SendWords().IsMatch(name)) return Send;
        if (PermissionWords().IsMatch(name) && !cookies) return Permission;
        if (hasDraft && MaybeSendWords().IsMatch(name)) return Send;
        if (dialogText.Length > 0 && Affirm().IsMatch(name) && DangerText().Match(dialogText) is { Success: true } m)
            return Click(m.Value.Trim(), "button", app, "", false, "") ?? Delete;
        return null;
    }

    /// <param name="typed">What was last typed into the focused place, for terminals and the Run box.</param>
    public static Risk? Key(string chord, string app, string window, Node? focused, string typed)
    {
        var k = chord.Trim().ToLowerInvariant().Replace("control", "ctrl").Replace("return", "enter").Replace("escape", "esc");
        var editing = focused?.Editable == true;
        if (k is "delete" or "del" or "shift+delete" or "shift+del" or "ctrl+d")
        {
            if (editing) return null;
            if (app.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return k.StartsWith("shift") ? Delete : Recycle;
            return MailApps.Contains(app) ? Delete : null;
        }
        var enters = k is "enter" or "ctrl+enter" or "alt+enter" or "alt+s" or "space" or "ctrl+shift+enter";
        if (!enters) return null;
        if (IsTerminal(app, focused?.Name ?? ""))
            return k == "space" ? null : typed.Trim().Length == 0 ? Command : Shell(typed);
        if (app.Equals("explorer", StringComparison.OrdinalIgnoreCase) && window == "Run") return k == "space" ? null : typed.Contains(' ') ? Shell(typed) : Open(typed.Trim());
        if (focused is { Editable: false } f && k is "enter" or "space")
            return Click(focused!.Name, focused.Type, app, window, false, "");
        if (k is "space") return null;
        if (k == "alt+s") return MailApps.Contains(app) ? Send : null;
        if (ChatApps.Contains(app)) return Send;
        if (k == "ctrl+enter" && (MailApps.Contains(app) || Browsers.Contains(app))) return Send;
        if (Browsers.Contains(app) && editing && MessageBox().IsMatch(focused!.Name)) return Send;
        return null;
    }

    static readonly HashSet<string> Runnable = new(StringComparer.OrdinalIgnoreCase)
    { ".msi", ".msix", ".appx", ".msixbundle", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".reg", ".scr", ".hta", ".jar", ".com", ".pif", ".cpl", ".appinstaller", ".py" };

    public static Risk? Open(string target)
    {
        target = target.Trim().Trim('"');
        if (Regex.IsMatch(target, @"^https?://", O)) return null;
        if (target.StartsWith(@"\\") || target.StartsWith("//") || target.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return Network;
        if (Regex.IsMatch(target, @"^(ms-settings|shell|mailto|tel|ms-windows-store|spotify|calculator|ms-screenclip|steam):", O)) return null;
        if (Regex.IsMatch(target, @"^[a-z][a-z0-9+.-]{2,}:", O)) return Declared with { Title = "Open this link in an app?", Could = "The app that handles it may start doing something straight away." };
        var ext = SafeExtension(target);
        if (Runnable.Contains(ext)) return Install;
        if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(target, @"\\(downloads|temp|tmp|appdata\\local\\temp|desktop)\\", O)) return Install;
        return null;
    }

    static string SafeExtension(string p) { try { return Path.GetExtension(p); } catch (ArgumentException) { return ""; } }

    [GeneratedRegex(@"(\\|/)\.(ssh|aws|gnupg|kube|docker)(\\|/|$)|\.env(\.|$|\s|['""])|id_(rsa|ed25519|ecdsa|dsa)|\.pem\b|\.pfx\b|\.p12\b|\.kdbx?\b|\.credentials|credentials(\.json|\.db)?\b|login data|\\cookies\b|key[34]\.db|logins\.json|wallet\.dat|\\config\\(sam|system|security)\b|hosts\.yml|\.npmrc|\.git-credentials|\.netrc|_netrc|web data|local state|cmdkey|vaultcmd", O)] private static partial Regex SecretPath();
    public static bool IsSecret(string s) => SecretPath().IsMatch(s);

    static readonly Regex ProtectedPlace = new(@"^[a-z]:\\(windows|program files|program files \(x86\)|programdata|boot|recovery)(\\|$)|\\start menu\\programs\\startup(\\|$)|\\(windowspowershell|powershell)\\.*profile\.ps1$", O | RegexOptions.Compiled);
    public static bool IsProtected(string path) => ProtectedPlace.IsMatch(path);

    static readonly HashSet<string> ReadOnlyCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "dir", "ls", "gci", "cat", "gc", "type", "echo", "write-output", "write-host", "pwd", "gl", "whoami", "hostname", "ver", "systeminfo", "tasklist", "ps", "gps", "gsv", "date",
        "select-object", "select", "where-object", "where", "?", "sort-object", "sort", "group-object", "group", "measure-object", "measure", "format-table", "ft", "format-list", "fl", "format-wide", "fw",
        "out-string", "convertto-json", "convertfrom-json", "convertto-csv", "convertfrom-csv", "select-string", "sls", "findstr", "find", "test-path", "resolve-path", "split-path", "join-path", "compare-object",
        "import-csv", "gcm", "gm", "gcim", "gp", "gpv", "gv", "where.exe", "tree", "ipconfig", "winver", "get-filehash", "foreach-object", "foreach", "%", "out-null", "start-sleep", "sleep", "get-date", "set-location", "cd", "chdir", "sl"
    };
    static readonly HashSet<string> NotReadOnlyGets = new(StringComparer.OrdinalIgnoreCase) { "get-credential", "get-windowsupdatelog" };

    /// <summary>
    /// Null only when every part of the command is known to read and nothing else.
    /// Anything unfamiliar counts as a change, so a new trick fails towards asking.
    /// </summary>
    public static Risk? Shell(string command)
    {
        if (IsSecret(command)) return Secret;
        // Merely reading \\server\share signs in to that server, so it counts as network use.
        if (Regex.IsMatch(command, @"(^|[\s'""(=,])(\\\\|//)[^\\/\s]")) return Network;
        if (IsReadOnly(command)) return null;
        var c = command;
        if (Regex.IsMatch(c, @"\b(remove-item|ri|rm|del|delete|erase|rd|rmdir|clear-(content|item|recyclebin|disk)|format-volume|format|diskpart|cipher|vssadmin|remove-partition|initialize-disk)\b", O)) return Delete;
        if (Regex.IsMatch(c, @"\b(stop-process|spps|kill|taskkill)\b", O)) return Close;
        if (Regex.IsMatch(c, @"\b(winget|choco|scoop|msiexec|(pip3?|npm|pnpm|yarn|cargo|gem|dotnet|uv)(\.exe)?\s+(-\S+\s+)*(install|add|i|uninstall|remove|tool)|add-appxpackage|remove-appx\w*|install-\w+|uninstall-\w+)\b", O)) return Install;
        if (Regex.IsMatch(c, @"\b(shutdown|stop-computer|restart-computer|logoff|bcdedit|reg(\.exe)?\s|regedit|set-service|stop-service|restart-service|sc(\.exe)?\s|netsh|schtasks|\w+-scheduledtask\w*|set-mppreference|add-mppreference|(dis|en)able-\w+|set-executionpolicy|icacls|takeown|powercfg|net\s+(user|localgroup|stop|start|share)|hklm:|hkcu:|setx|\[environment\]::setenv)", O)) return System;
        if (Regex.IsMatch(c, @"\b(invoke-webrequest|iwr|invoke-restmethod|irm|curl|wget|start-bitstransfer|bitsadmin|certutil|ssh|scp|sftp|ftp|telnet|nc|git\s+(push|clone|pull|fetch)|net\.webclient|httpclient|test-netconnection|resolve-dnsname|nslookup|ping|new-pssession|enter-pssession|invoke-command)\b", O)) return Network;
        return Command;
    }

    public static bool IsReadOnly(string command)
    {
        // Quoted text is data, unless it expands something.
        if (command.Contains('§')) return false;
        var s = Regex.Replace(command, @"'(?:[^']|'')*'", "§");
        if (Regex.IsMatch(s, "\"[^\"]*(\\$\\(|`)[^\"]*\"")) return false;
        s = Regex.Replace(s, "\"[^\"]*\"", "§");
        if (s.Contains('\'') || s.Contains('"')) return false;
        s = Regex.Replace(s, @"\$_\b|\$PSItem\b", "$0", O);
        // Redirection, call operators, sub-expressions, static calls, method calls and escapes all fail.
        if (Regex.IsMatch(s, @"[>`]|&|\$\(|@\(|::|<|\.\w+\s*\(|#|--%|\$\{|\\\\")) return false;
        if (Regex.IsMatch(s, @"\$env:\w+\s*=|\$\w+\s*[+\-*/]?=(?!=)|\$(global|script|profile)", O)) return false;
        s = Regex.Replace(s, @"@\{", "{");
        foreach (var raw in Regex.Split(s, @"[|;\n\r(){}]"))
        {
            var part = raw.Trim().TrimStart(',', '@').Trim();
            if (part.Length == 0) continue;
            var tokens = part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var first = tokens[0];
            // An expression or the tail of a parameter: cannot start a command.
            if (Regex.IsMatch(first, @"^(\$[\w.:\[\]]+|-\w+|\d[\w.]*|§|\.\w+)[,;]?$")) continue;
            // A hashtable entry such as Name='x' or Expression=
            if (Regex.IsMatch(part, @"^\w+\s*=")) { if (Regex.IsMatch(part, @"=\s*[a-z][\w-]*\s*$", O)) return false; continue; }
            if (first.Contains('\\') || first.Contains('/') || first.Contains(':')) return false;
            if (Regex.IsMatch(first, "^get-[a-z]+$", O)) { if (NotReadOnlyGets.Contains(first)) return false; continue; }
            if (!ReadOnlyCommands.Contains(first)) return false;
            if (first.Equals("ipconfig", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(part, @"release|renew|flush|register|setclassid", O)) return false;
            if (first.Equals("date", StringComparison.OrdinalIgnoreCase) && tokens.Length > 1) return false;
            // ForEach-Object can call a method by name: "| % Delete".
            if (first is "%" || first.StartsWith("foreach", StringComparison.OrdinalIgnoreCase)) if (tokens.Length > 1) return false;
        }
        return true;
    }
}
