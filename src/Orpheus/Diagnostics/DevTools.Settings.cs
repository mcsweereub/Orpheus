#if DEBUG
using System.IO;
using System.Text;
using System.Text.Json;
using Orpheus.Services;

namespace Orpheus.Diagnostics;

public static partial class DevTools
{
    /// <summary>The services behind Settings: keys, accounts, devices and updates. Nothing here uses the network.</summary>
    static void SettingsChecks(string dir, Action<bool, string> check, Action<string> log)
    {
        KeyChecks(Path.Combine(dir, "keys"), check, log);
        UpdateChecks(Path.Combine(dir, "updates"), check, log);
        AccountChecks(check);
    }

    static void KeyChecks(string root, Action<bool, string> check, Action<string> log)
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        int n = 0;
        string Folder(string? env = null)
        {
            var f = Directory.CreateDirectory(Path.Combine(root, (++n).ToString())).FullName;
            if (env != null) File.WriteAllBytes(Path.Combine(f, ".env"), Encoding.UTF8.GetBytes(env));
            return f;
        }
        static string Env(string f) => Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(f, ".env")));
        static bool NoTemp(string f) => !Directory.EnumerateFiles(f, "*.tmp").Any();
        const string Key = "TAVILY_API_KEY", Other = "SERPAPI_KEY";

        bool Is(string env) => ModuleKeys.IsSet(Folder(env), Key);
        check(Is("TAVILY_API_KEY=abc") && Is("export TAVILY_API_KEY=abc") && Is("  TAVILY_API_KEY = abc  \r\n") && Is("TAVILY_API_KEY='a b'\n") && Is("TAVILY_API_KEY=\"a#b\" # note\n") && Is("\uFEFFTAVILY_API_KEY=abc\r\n"),
            "keys: set values are seen (export, spaces, quotes, CRLF, BOM)");
        check(!Is("TAVILY_API_KEY=") && !Is("TAVILY_API_KEY=  # later\n") && !Is("TAVILY_API_KEY=''\n") && !Is("TAVILY_API_KEY=\"\"\n") && !Is("# TAVILY_API_KEY=abc\n") && !Is("TAVILY_API_KEY\n") && !Is("TAVILY_API_KEY=abc\nTAVILY_API_KEY=\n") && !Is("OTHER_TAVILY_API_KEY=abc\n"),
            "keys: empty, commented and overridden values aren't");

        void Sets(string what, string before, string value, string after)
        {
            var f = Folder(before);
            var error = ModuleKeys.Set(f, Key, value);
            check(error == null && Env(f) == after && NoTemp(f) && ModuleKeys.IsSet(f, Key), "keys: " + what + (error == null ? "" : ": " + error));
        }
        Sets("replaces one line and keeps CRLF, BOM and the rest", "\uFEFF# mine\r\nA=1\r\nTAVILY_API_KEY=old\r\nB='two words'\r\n", "new", "\uFEFF# mine\r\nA=1\r\nTAVILY_API_KEY=new\r\nB='two words'\r\n");
        Sets("keeps export and the comment after the value", "export TAVILY_API_KEY=old  # mine\nB=2", "new", "export TAVILY_API_KEY=new  # mine\nB=2");
        Sets("fills an empty line with a comment", "TAVILY_API_KEY=   # paste here\n", "new", "TAVILY_API_KEY=new   # paste here\n");
        Sets("keeps a comment clear of the value", "TAVILY_API_KEY='old'#c\n", "new", "TAVILY_API_KEY=new #c\n");
        Sets("uses a commented-out line when there's no live one", "A=1\r\n# TAVILY_API_KEY=example\r\nB=2\r\n", "new", "A=1\r\nTAVILY_API_KEY=new\r\nB=2\r\n");
        Sets("prefers the live line to a commented one", "# TAVILY_API_KEY=x\nTAVILY_API_KEY=old\n", "new", "# TAVILY_API_KEY=x\nTAVILY_API_KEY=new\n");
        Sets("changes the line that counts when there are two", "TAVILY_API_KEY=a\nTAVILY_API_KEY=b\n", "new", "TAVILY_API_KEY=a\nTAVILY_API_KEY=new\n");
        Sets("replaces a quoted value over two lines", "TAVILY_API_KEY='one\ntwo'\nB=2\n", "new", "TAVILY_API_KEY=new\nB=2\n");
        Sets("adds a missing line, matching the line endings", "A=1\r\nB=2", "new", "A=1\r\nB=2\r\nTAVILY_API_KEY=new\r\n");
        Sets("adds '=' to a bare name", "TAVILY_API_KEY\n", "new", "TAVILY_API_KEY=new\n");
        Sets("trims, and quotes what needs it", "TAVILY_API_KEY=\n", "  a b#c'd\"e\\f  ", "TAVILY_API_KEY='a b#c\\'d\"e\\\\f'\n");

        var binary = Folder();
        File.WriteAllBytes(Path.Combine(binary, ".env"), [0x41, 0x3D, 0xE9, 0xFF, 0x0A]); // not UTF-8
        check(ModuleKeys.Set(binary, Key, "new") == null && File.ReadAllBytes(Path.Combine(binary, ".env")).Take(5).SequenceEqual(new byte[] { 0x41, 0x3D, 0xE9, 0xFF, 0x0A }), "keys: other bytes are untouched whatever their encoding");

        var fresh = Folder();
        File.WriteAllText(Path.Combine(fresh, ".env.example"), "# Free key\nTAVILY_API_KEY=\nSERPAPI_KEY=\n");
        check(ModuleKeys.Remove(fresh, Key) == null && !File.Exists(Path.Combine(fresh, ".env")), "keys: removing doesn't create .env");
        check(ModuleKeys.Set(fresh, Key, "new") == null && Env(fresh) == "# Free key\nTAVILY_API_KEY=new\nSERPAPI_KEY=\n" && NoTemp(fresh), "keys: .env starts from .env.example");
        var none = Folder();
        check(ModuleKeys.Set(none, Key, "new") == null && Env(none) == "TAVILY_API_KEY=new\n", "keys: .env is made when there's no example");

        var two = Folder("TAVILY_API_KEY=a\r\nSERPAPI_KEY=keep\r\nTAVILY_API_KEY='b' # note\r\n");
        check(ModuleKeys.Remove(two, Key) == null && Env(two) == "TAVILY_API_KEY=\r\nSERPAPI_KEY=keep\r\nTAVILY_API_KEY= # note\r\n" && !ModuleKeys.IsSet(two, Key) && ModuleKeys.IsSet(two, Other), "keys: removing empties every copy and leaves the rest");

        var same = Folder("A=1\n");
        var bad = new[] { "", "   ", "a\nb", "a\rb", "a\tb", "a\0b", "a\u2028b", "a\uD800b", new string('x', 501), "a${HOME}b" };
        var errors = bad.Select(v => ModuleKeys.Set(same, Key, v)).ToList();
        check(errors.All(e => e != null) && Env(same) == "A=1\n" && errors.All(e => !e!.Contains("HOME") && !e.Contains("xxx")), "keys: bad values are refused without repeating them");
        check(ModuleKeys.Set(same, Key, new string('x', 500)) == null, "keys: 500 characters is allowed");
        check(ModuleKeys.Set(same, "PATH", "x") != null && ModuleKeys.Set(@"\\server\share", Key, "x") != null && !ModuleKeys.IsSet(@"\\server\share", Key), "keys: unknown names and network folders are refused");

        var broken = Folder("A='unclosed\nB=2\n");
        var brokenError = ModuleKeys.Set(broken, Key, "has space");
        check(brokenError != null && Env(broken) == "A='unclosed\nB=2\n" && NoTemp(broken), "keys: a file an added line wouldn't be read from is left alone");

        var locked = Folder("A=1\n");
        var lockedFile = Path.Combine(locked, ".env");
        File.SetAttributes(lockedFile, FileAttributes.ReadOnly);
        var lockedError = ModuleKeys.Set(locked, Key, "secretvalue");
        check(lockedError != null && !lockedError.Contains("secretvalue") && NoTemp(locked) && Env(locked) == "A=1\n", "keys: a file that can't be written gives an error and no temporary file");
        File.SetAttributes(lockedFile, FileAttributes.Normal);

        var linked = Folder();
        var target = Path.Combine(root, "elsewhere.txt");
        File.WriteAllText(target, "TAVILY_API_KEY=abc\n");
        try
        {
            File.CreateSymbolicLink(Path.Combine(linked, ".env"), target);
            check(ModuleKeys.Set(linked, Key, "new") != null && !ModuleKeys.IsSet(linked, Key) && File.ReadAllText(target) == "TAVILY_API_KEY=abc\n", "keys: a linked .env is left alone");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { log("skipped: keys: linked .env (Windows wouldn't make a link)"); }

        var git = Folder();
        bool Ignored(string? text)
        {
            var file = Path.Combine(git, ".gitignore");
            if (text == null) File.Delete(file); else File.WriteAllText(file, text);
            return ModuleKeys.EnvIgnored(git);
        }
        check(Ignored(null) && Ignored(".venv/\r\n.env\r\n") && Ignored("/.env\n") && Ignored("*.env\n") && !Ignored(".venv/\n# .env\n") && !Ignored(".env\n!.env\n"), "keys: .gitignore is read for .env");
        Directory.CreateDirectory(Path.Combine(git, ".git"));
        check(!Ignored(null), "keys: a git folder with no .gitignore is flagged");

        // Module folders: The Informant's keys live beside its GUI; only projects with a module appear.
        var work = Path.GetFullPath(Path.Combine(root, "work"));
        foreach (var p in new[] { "TheInformant", "TheInformantGUI", "Finigan" }) Directory.CreateDirectory(Path.Combine(work, p));
        File.WriteAllText(Path.Combine(work, "TheInformant", ".env"), "GUARDIAN_API_KEY=abc\n");
        var modules = ConfigService.Current.Modules;
        var kept = modules.ToList();
        modules.Clear();
        modules.Add(new() { Id = "informant", Folder = Path.Combine(work, "TheInformantGUI") + "\\" });
        modules.Add(new() { Id = "finigan", Folder = Path.Combine(work, "Finigan") });
        modules.Add(new() { Id = "dealer", Folder = Path.Combine(work, "Dealer") }); // not there
        var groups = ModuleKeys.Groups();
        check(groups.Count == 2 && groups[0] is { Project: "The Informant", ModuleId: "informant" } && groups[0].Folder == Path.Combine(work, "TheInformant") && groups[1].ModuleId == "finigan"
              && groups[0].Keys.Single(k => k.IsSet).Info.Name == "GUARDIAN_API_KEY" && !groups[0].Keys[0].Info.Optional, "keys: only projects that are here are listed, with what's set");
        modules.Clear();
        modules.AddRange(kept);

        // Left for checking with python-dotenv by hand: each name should read back as the value beside it.
        var trip = Folder();
        var values = new[] { "plain-Value_1", "with space", "a#b", "a #b", "it's", "say \"hi\"", @"back\slash\n", @"ends\", "'quoted'", "\"double\"", "$HOME $ { }", "a=b", "caf\u00E9 \u00A3 \u2019 \U0001F600", "abcd efgh ijkl mnop", "#start", @"\'" };
        var names = ModuleKeys.Catalogue("TheInformant").Concat(ModuleKeys.Catalogue("Dealer")).Select(k => k.Name).Distinct().ToArray();
        var expected = new Dictionary<string, string>();
        bool all = true;
        for (int i = 0; i < values.Length; i++)
        {
            // A folder each, as there are more tricky values than names.
            var f = Directory.CreateDirectory(Path.Combine(trip, i.ToString())).FullName;
            File.WriteAllText(Path.Combine(f, ".env"), "\uFEFFA=1\r\n", new UTF8Encoding(false));
            all &= ModuleKeys.Set(f, names[i % names.Length], values[i]) == null && ModuleKeys.IsSet(f, names[i % names.Length])
                   && ModuleKeys.Set(f, names[i % names.Length], values[i]) == null;
            expected[$"{i}|{names[i % names.Length]}"] = values[i];
        }
        File.WriteAllText(Path.Combine(trip, "expected.json"), JsonSerializer.Serialize(expected));
        check(all, "keys: awkward values save, and save again over themselves");
    }

    static void UpdateChecks(string root, Action<bool, string> check, Action<string> log)
    {
        if (Directory.Exists(root))
        {
            // Git marks its objects read-only.
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
        Directory.CreateDirectory(root);

        // Finding programs.
        var a = Directory.CreateDirectory(Path.Combine(root, "a b")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(root, "b")).FullName;
        File.WriteAllText(Path.Combine(b, "tool.cmd"), "");
        var folders = Cli.Folders($"\"{a}\";{b};;", $@"{b.ToUpperInvariant()};\\server\share;Z:", null);
        check(folders.Count(f => f.Equals(a, StringComparison.OrdinalIgnoreCase) || f.Equals(b, StringComparison.OrdinalIgnoreCase)) == 2 && !folders.Any(f => f.StartsWith(@"\\")),
            "programs: PATH lists are split, unquoted, without repeats or network folders");
        check(Cli.Find("tool", folders) == Path.Combine(b, "tool.cmd") && Cli.Find("missing", folders) == null && Cli.Find("", folders) == null, "programs: found by name in the PATH folders");
        check(Cli.SearchFolders().Any(f => f.EndsWith(@".cargo\bin", StringComparison.OrdinalIgnoreCase)), "programs: setup.ps1's extra folders are searched");
        Updates.ToolDef Tool(string command, string path) => new("T", command, path, "A.B", false, "", "");
        check(Updates.IsInstalled(Tool("tool", ""), folders) && !Updates.IsInstalled(Tool("missing", ""), folders)
              && Updates.IsInstalled(Tool("", "%SystemRoot%\\notepad.exe"), []) && !Updates.IsInstalled(Tool("", Path.Combine(a, "no.exe")), folders), "tools: installed means the command or the file is there");
        check(Cli.Quote("it's \u2019") == "'it''s \u2019\u2019'", "programs: quotes are doubled for PowerShell");

        // winget's table.
        const string table = """
            Name                                  Id                          Version     Available   Source
            -----------------------------------------------------------------------------------------------
            Git                                   Git.Git                     2.50.0      2.52.0      winget
            A very long name cut off by winge…    astral-sh.uv                0.8.0       0.9.1       winget
            PowerShell 7-x64                      Microsoft.PowerShell        < 7.5.0     7.5.4       winget
            Node.js (LTS)                         OpenJS.NodeJS.LTS           Unknown     24.1.0      winget
            GitHub CLI                            GitHub.cli                  2.70.0      2.8…        winget
            Microsoft .NET SDK 10.0               Microsoft.DotNet.SDK.10     10.0.100
            10.0.101    winget
            Rustup                                Rustlang.Rust…              1.28.0      1.29.0      winget
            Ollama                                Ollama.Ollama               0.13.0
            Something.Git.Git                     Something.Git.GitExtra      1.0         2.0         winget
            6 upgrades available.
            """;
        var ids = new[] { "Git.Git", "astral-sh.uv", "Microsoft.PowerShell", "OpenJS.NodeJS.LTS", "GitHub.cli", "Microsoft.DotNet.SDK.10", "Rustlang.Rustup", "Ollama.Ollama" };
        var got = Updates.ReadUpgrades("\r   - \r   \\ \r" + table.Replace("\n", "\r\n"), ids);
        check(got.Count == 4 && got["Git.Git"] == "2.52.0" && got["astral-sh.uv"] == "0.9.1" && got["Microsoft.PowerShell"] == "7.5.4" && got["OpenJS.NodeJS.LTS"] == "24.1.0",
            "tools: newer versions read from winget's table; cut and wrapped rows give nothing");
        check(Updates.ReadUpgrades("No installed package found matching input criteria.", ids).Count == 0, "tools: no table, no versions");

        // workspace.json.
        var (projects, tools) = Updates.Read("""
            {"projects":[{"name":"Orpheus","path":"Orpheus","about":"Hub"},{"name":"X","path":"Apps\\X","private":true},{"name":"Bad","path":"..\\x"},{"name":"Bad2","path":"C:\\x"}],
             "tools":[{"name":"Git","command":"git","winget":"Git.Git","required":true},{"name":"C++","command":"","path":"%SystemRoot%","winget":"M.B","override":"--a b"},{"name":"Bad","winget":"x; calc"}]}
            """);
        check(projects.Count == 2 && projects[1] is { Name: "X", Private: true } && tools.Count == 2 && tools[0] is { Required: true, Command: "git" } && tools[1].Override == "--a b",
            "workspace.json is read, and odd paths and ids are left out");
        check(Updates.Read("not json") is { Projects.Count: 0, Tools.Count: 0 } && Updates.Read("[]") is { Projects.Count: 0 }, "a broken workspace.json gives nothing");
        if (Workspace.Source is { } source)
        {
            var real = Updates.Read(File.ReadAllText(Path.Combine(source, "setup", "workspace.json")));
            check(real.Projects.Any(p => p.Name == "Orpheus") && real.Tools.Any(t => t.Winget == "Git.Git"), "this source's workspace.json is read");
        }
        else log("skipped: this build isn't running from the source folder");

        Task.Run(Updates.DailyCheck).GetAwaiter().GetResult();
        check(!File.Exists(Path.Combine(ConfigService.LocalDataDir, "updates.json")), "the daily check doesn't run in a test");
        check(new Models.HubConfig().CheckForUpdates && ConfigService.Parse("{}")!.CheckForUpdates, "checking for updates is on unless turned off");

        GitChecks(Path.Combine(root, "git"), check, log);
    }

    static void GitChecks(string root, Action<bool, string> check, Action<string> log)
    {
        if (Cli.Find("git.exe") is not { } git) { log("skipped: git isn't installed"); return; }
        Directory.CreateDirectory(root);
        string Git(string dir, params string[] args)
        {
            var r = Cli.Run(git, ["-c", "safe.directory=*", "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false", "-c", "core.autocrlf=false", "-C", dir, .. args], TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
            return r is { Code: 0 } ? r.Out.Trim() : throw new InvalidOperationException($"git {string.Join(' ', args)}: {r?.Err}");
        }
        string Commit(string dir, string file)
        {
            File.WriteAllText(Path.Combine(dir, file), file);
            Git(dir, "add", "-A");
            Git(dir, "commit", "-q", "-m", file);
            return Git(dir, "rev-parse", "HEAD");
        }
        string Clone(string name)
        {
            Git(root, "clone", "-q", Path.Combine(root, "origin.git"), name);
            return Path.Combine(root, name);
        }
        ProjectState State(string dir, string? installed = null) =>
            Task.Run(() => Updates.CheckProject(git, new("P", "P", false, "About"), dir, installed)).GetAwaiter().GetResult();

        Git(root, "init", "-q", "--bare", "-b", "main", "origin.git");
        var author = Clone("author");
        Git(author, "checkout", "-q", "-B", "main");
        var first = Commit(author, "one");
        Git(author, "push", "-q", "origin", "main");
        var here = Clone("here");

        var s = State(here, first);
        check(s is { Status: ProjectStatus.UpToDate, Installed: true, Detail: "" }, $"git: the same commit is up to date ({s.Status}, {s.Detail})");

        Commit(here, "mine");
        File.WriteAllText(Path.Combine(here, "unsaved"), "x");
        s = State(here, first);
        check(s.Status == ProjectStatus.UpToDate && s.Detail == "1 change here isn't on GitHub yet. Has unsaved edits. The code here is newer than the installed app", $"git: ahead, unsaved and not installed yet ({s.Detail})");

        var second = Commit(author, "two");
        Git(author, "push", "-q", "origin", "main");
        var before = Git(here, "rev-parse", "HEAD") + Git(here, "for-each-ref");
        s = State(here);
        check(s.Status == ProjectStatus.NewVersion && s.Detail.StartsWith("There's a newer version"), $"git: something new on the remote ({s.Status}, {s.Detail})");
        check(Git(here, "rev-parse", "HEAD") + Git(here, "for-each-ref") == before && !File.Exists(Path.Combine(here, ".git", "FETCH_HEAD")), "git: checking changes nothing in the folder");

        // An older commit checked out than the one installed isn't "newer than the installed app".
        var old = Clone("old");
        Git(old, "reset", "-q", "--hard", first);
        s = State(old, second);
        check(s.Status == ProjectStatus.NewVersion && !s.Detail.Contains("installed app"), $"git: behind ({s.Detail})");

        Git(old, "checkout", "-q", "-b", "side");
        s = State(old);
        check(s.Status == ProjectStatus.Unknown && s.Detail.Contains("'side'"), $"git: another branch isn't compared ({s.Detail})");
        Git(old, "checkout", "-q", "--detach");
        check(State(old) is { Status: ProjectStatus.Unknown }, "git: no branch isn't compared");

        Git(here, "remote", "set-url", "origin", Path.Combine(root, "gone.git"));
        s = State(here);
        check(s.Status == ProjectStatus.Unknown && s.Detail.StartsWith("Couldn't reach"), $"git: an unreachable remote is unknown ({s.Detail})");
        check(State(Path.Combine(root, "nothing")) is { Status: ProjectStatus.NotInstalled, Installed: false }, "git: a missing folder is not installed");
        check(State(Directory.CreateDirectory(Path.Combine(root, "plain")).FullName) is { Status: ProjectStatus.Unknown, Installed: true }, "git: a folder that isn't a git copy is unknown");
    }

    static void AccountChecks(Action<bool, string> check)
    {
        using var doc = JsonDocument.Parse("""
            {"BackendState":"Running","Self":{"HostName":"this-pc","OS":"windows","UserID":7,"TailscaleIPs":["fd7a::1","100.64.0.1"],"Online":true,"LastSeen":"0001-01-01T00:00:00Z"},
             "Peer":{"a":{"HostName":"localhost","DNSName":"my-phone.example.ts.net.","OS":"iOS","TailscaleIPs":["100.64.0.2"],"Online":false,"LastSeen":"2026-01-02T03:04:05Z"},
                     "b":{"HostName":"box","OS":"linux","TailscaleIPs":["100.64.0.3"],"Online":true}},
             "User":{"7":{"LoginName":"someone@example.invalid"}}}
            """);
        var d = Link.Tailscale.ReadDevices(doc.RootElement);
        check(d.Count == 3 && d[0] is { IsThis: true, Os: "Windows", Address: "100.64.0.1", Online: true, LastSeen: null }
              && d[1] is { Name: "my-phone", Os: "iPhone or iPad", Online: false, IsThis: false } && d[1].LastSeen == new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc)
              && d[2].Os == "Linux", "devices: names, systems, addresses and last seen");
        check(Accounts.ReadTailscale(doc.RootElement) is { SignedIn: true, Who: "someone@example.invalid", Plan: "" }, "accounts: Tailscale signed in");
        using var outNow = JsonDocument.Parse("""{"BackendState":"NeedsLogin"}""");
        check(Accounts.ReadTailscale(outNow.RootElement).SignedIn == false, "accounts: Tailscale signed out");
        check(Accounts.ReadClaude("""{"loggedIn":true,"subscriptionType":"max","email":"a@example.invalid"}""") is { SignedIn: true, Plan: "Max", Who: "a@example.invalid" }
              && Accounts.ReadClaude("""{"loggedIn":false}""").SignedIn == false && Accounts.ReadClaude("oops").SignedIn == null && Accounts.ReadClaude(null).SignedIn == null, "accounts: Claude's status is read");
    }
}
#endif
