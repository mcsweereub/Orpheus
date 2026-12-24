using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Orpheus.Services;

[JsonConverter(typeof(JsonStringEnumConverter<ProjectStatus>))]
public enum ProjectStatus { UpToDate, NewVersion, NotInstalled, Unknown }

public record ProjectState(string Name, string About, string Folder, bool Installed, ProjectStatus Status, string Detail);

public record ToolState(string Name, string About, string WingetId, bool Installed, bool Required, string? NewVersion);

/// <summary>The last check, and when it was (UTC).</summary>
public record UpdateState(DateTime CheckedAt, List<ProjectState> Projects, List<ToolState> Tools);

/// <summary>
/// What's on this PC and what's newer, from setup\workspace.json. Checking changes nothing: GitHub is only
/// asked where each branch is. Updating and installing happen in a window of their own, where you can watch.
/// </summary>
public static class Updates
{
    internal sealed record ProjectDef(string Name, string Path, bool Private, string About);
    internal sealed record ToolDef(string Name, string Command, string Path, string Winget, bool Required, string About, string Override);

    /// <summary>Raised after a check, on the thread that asked for it.</summary>
    public static event Action? Changed;

    static string StoreFile => Path.Combine(ConfigService.LocalDataDir, "updates.json");
    static UpdateState? _last;

    public static UpdateState? Last
    {
        get
        {
            if (_last != null) return _last;
            try
            {
                var s = File.Exists(StoreFile) ? JsonSerializer.Deserialize<UpdateState>(File.ReadAllText(StoreFile)) : null;
                if (s is { Projects: not null, Tools: not null }) _last = s;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            return _last;
        }
    }

    /// <summary>How many projects and tools have a new version.</summary>
    public static int Count => Last is { } s
        ? s.Projects.Count(p => p.Status == ProjectStatus.NewVersion) + s.Tools.Count(t => t.NewVersion != null) : 0;

    static void Keep(UpdateState state)
    {
        _last = state;
        try
        {
            Directory.CreateDirectory(ConfigService.LocalDataDir);
            File.WriteAllText(StoreFile + ".tmp", JsonSerializer.Serialize(state));
            File.Move(StoreFile + ".tmp", StoreFile, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Changed?.Invoke();
    }

    /// <summary>Checks every project, and the tools too if asked (otherwise the last answers for them are kept).</summary>
    public static async Task<UpdateState> Check(bool tools)
    {
        var state = await Gather(tools);
        Keep(state);
        return state;
    }

    static async Task<UpdateState> Gather(bool tools)
    {
        var last = Last;
        var (projectDefs, toolDefs) = Load();
        var projects = Task.Run(() => CheckProjects(projectDefs));
        var toolStates = tools ? Task.Run(() => CheckTools(toolDefs)) : Task.FromResult(last?.Tools ?? []);
        return new UpdateState(DateTime.UtcNow, await projects, await toolStates);
    }

    static bool _daily, _asked;

    /// <summary>Once a day, if you've left it on: looks for new versions of the projects. Never during tests or captures.</summary>
    public static async Task DailyCheck()
    {
        if (_daily || TestRun() || !ConfigService.Current.CheckForUpdates || Workspace.Source == null) return;
        // Updates that were waiting when Orpheus last closed may be why it closed, so those are looked at again straight away.
        bool again = !_asked && Count > 0;
        _asked = true;
        if (!again && Last is { } s && DateTime.UtcNow - s.CheckedAt is var age && age >= TimeSpan.Zero && age < TimeSpan.FromHours(20)) return;
        _daily = true;
        try
        {
            var state = await Gather(tools: false);
            // Offline, nothing answers: keep what was known and try again next time.
            if (state.Projects.Any(p => p.Status is ProjectStatus.UpToDate or ProjectStatus.NewVersion)) Keep(state);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
        finally { _daily = false; }
    }

    static bool TestRun() =>
#if DEBUG
        ConfigService.IsScratch ||
#endif
        Link.LinkService.Offline ||
        Environment.GetCommandLineArgs().Any(a => a is "--selftest" or "--capture" or "--linktest" or "--moduletest" or "--hubkit");

    // ---- workspace.json ---------------------------------------------------------------------

    static (List<ProjectDef>, List<ToolDef>) Load()
    {
        if (Workspace.Source is not { } source) return ([], []);
        try { return Read(File.ReadAllText(Path.Combine(source, "setup", "workspace.json"))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return ([], []); }
    }

    internal static (List<ProjectDef> Projects, List<ToolDef> Tools) Read(string json)
    {
        var projects = new List<ProjectDef>();
        var tools = new List<ToolDef>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            static string Text(JsonElement e, string name) =>
                e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            static bool Flag(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
            static IEnumerable<JsonElement> Items(JsonElement root, string name) =>
                root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array
                    ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object) : [];

            foreach (var p in Items(doc.RootElement, "projects"))
            {
                var path = Text(p, "path");
                // Only folders inside the workspace.
                if (Text(p, "name").Length == 0 || path.Length == 0 || Path.IsPathRooted(path) || path.Split('\\', '/').Contains("..")) continue;
                projects.Add(new(Text(p, "name"), path, Flag(p, "private"), Text(p, "about")));
            }
            foreach (var t in Items(doc.RootElement, "tools"))
            {
                if (Text(t, "name").Length == 0 || !Regex.IsMatch(Text(t, "winget"), @"^[A-Za-z0-9][A-Za-z0-9.\-_+]*$")) continue;
                tools.Add(new(Text(t, "name"), Text(t, "command"), Text(t, "path"), Text(t, "winget"), Flag(t, "required"), Text(t, "about"), Text(t, "override")));
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        return (projects, tools);
    }

    // ---- Projects ---------------------------------------------------------------------------

    static async Task<List<ProjectState>> CheckProjects(List<ProjectDef> defs)
    {
        if (Workspace.Source is not { } source || Path.GetDirectoryName(source) is not { } root) return [];
        var git = Cli.Find("git.exe");
        string? installed = null;
        try
        {
            var stamp = Path.Combine(ConfigService.LocalDataDir, "installed-commit.txt");
            if (File.Exists(stamp)) installed = File.ReadLines(stamp).FirstOrDefault()?.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        using var gate = new SemaphoreSlim(5);
        return [.. await Task.WhenAll(defs.Select(async d =>
        {
            await gate.WaitAsync();
            try { return await CheckProject(git, d, Path.Combine(root, d.Path), d.Name == "Orpheus" ? installed : null); }
            finally { gate.Release(); }
        }))];
    }

    internal static async Task<ProjectState> CheckProject(string? git, ProjectDef def, string folder, string? installedCommit)
    {
        ProjectState State(ProjectStatus status, string detail, bool installed = true) =>
            new(def.Name, def.About, folder, installed, status, detail);

        if (PathSafety.IsRemote(folder)) return State(ProjectStatus.Unknown, "It's on a network drive, so it isn't checked");
        if (!Directory.Exists(folder)) return State(ProjectStatus.NotInstalled, "", installed: false);
        var dotGit = Path.Combine(folder, ".git");
        if (!Directory.Exists(dotGit) && !File.Exists(dotGit)) return State(ProjectStatus.Unknown, "It's here, but not as a copy from GitHub");
        if (git == null) return State(ProjectStatus.Unknown, "Git isn't installed");

        var env = new Dictionary<string, string?> { ["GIT_TERMINAL_PROMPT"] = "0", ["GCM_INTERACTIVE"] = "never", ["GIT_OPTIONAL_LOCKS"] = "0" };
        Task<Cli.Result?> Git(params string[] args) => Cli.Run(git,
            ["-c", "safe.directory=*", "-C", folder, "-c", "credential.interactive=false", "-c", "core.fsmonitor=false", .. args],
            TimeSpan.FromSeconds(30), env);

        var branch = (await Git("symbolic-ref", "--short", "-q", "HEAD"))?.Out.Trim() ?? "";
        var head = await Git("rev-parse", "HEAD");
        if (head is not { Code: 0 }) return State(ProjectStatus.Unknown, "Git couldn't read this folder");
        var here = head.Out.Trim();
        var notes = new List<string>();
        var status = ProjectStatus.Unknown;

        if (branch is not ("main" or "master"))
            notes.Add(branch.Length == 0 ? "No branch is checked out, so it isn't checked" : $"It's on the branch '{branch}', not main, so it isn't checked");
        else
        {
            var remote = await Git("ls-remote", "origin", $"refs/heads/{branch}");
            var there = remote is { Code: 0 } ? remote.Out.Split(['\t', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() : null;
            if (remote is not { Code: 0 }) notes.Add("Couldn't reach GitHub (offline, or not signed in?)");
            else if (there == null) notes.Add($"GitHub has no '{branch}' branch for it");
            else
            {
                status = there == here || (await Git("merge-base", "--is-ancestor", there, here))?.Code == 0
                    ? ProjectStatus.UpToDate : ProjectStatus.NewVersion;
                if (status == ProjectStatus.NewVersion) notes.Add("There's a newer version on GitHub");
                // Only works when GitHub's commit is here too; after a new one it can't be counted without fetching.
                if (there != here && await Git("rev-list", "--count", $"{there}..{here}") is { Code: 0 } n && int.TryParse(n.Out.Trim(), out var ahead) && ahead > 0)
                    notes.Add(ahead == 1 ? "1 change here isn't on GitHub yet" : $"{ahead} changes here aren't on GitHub yet");
            }
        }

        if (await Git("status", "--porcelain") is { Code: 0 } edits && edits.Out.Trim().Length > 0) notes.Add("Has unsaved edits");
        // Not when the installed one is the newer of the two (an older commit checked out here).
        if (installedCommit is { Length: >= 40 } && installedCommit.All(char.IsAsciiHexDigit) && installedCommit != here &&
            (await Git("merge-base", "--is-ancestor", here, installedCommit))?.Code != 0)
            notes.Add("The code here is newer than the installed app");
        return State(status, string.Join(". ", notes));
    }

    // ---- Tools ------------------------------------------------------------------------------

    internal static bool IsInstalled(ToolDef t, IEnumerable<string> folders)
    {
        if (t.Path.Length == 0) return Cli.Find(t.Command, folders) != null;
        var path = Environment.ExpandEnvironmentVariables(t.Path);
        return !PathSafety.IsRemote(path) && (File.Exists(path) || Directory.Exists(path));
    }

    static async Task<List<ToolState>> CheckTools(List<ToolDef> defs)
    {
        var folders = Cli.SearchFolders();
        var found = defs.Select(d => (Def: d, Installed: IsInstalled(d, folders))).ToList();
        var newer = new Dictionary<string, string>();
        // Listing only: no agreements are accepted here.
        if (Cli.Find("winget.exe", folders) is { } winget &&
            await Cli.Run(winget, ["upgrade", "--include-unknown", "--disable-interactivity"], TimeSpan.FromSeconds(90)) is { } r)
            newer = ReadUpgrades(r.Out, defs.Select(d => d.Winget));
        return found.Select(f => new ToolState(f.Def.Name, f.Def.About, f.Def.Winget, f.Installed, f.Def.Required,
            f.Installed ? newer.GetValueOrDefault(f.Def.Winget) : null)).ToList();
    }

    static readonly Regex VersionText = new(@"^v?\d[0-9A-Za-z.+_\-]*$");

    /// <summary>
    /// The newer version winget lists for each of these ids. A row only counts when it reads exactly as
    /// "id version available winget": a wrapped or cut-off row gives no answer rather than a wrong one.
    /// </summary>
    internal static Dictionary<string, string> ReadUpgrades(string output, IEnumerable<string> ids)
    {
        var rows = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToList();
        var found = new Dictionary<string, string>();
        foreach (var id in ids)
        {
            var versions = new HashSet<string>();
            foreach (var words in rows)
            {
                int at = Array.LastIndexOf(words, id);
                if (at < 0) continue;
                var rest = words[(at + 1)..];
                if (rest is ["<" or ">", ..]) rest = rest[1..]; // "< 1.2": winget isn't sure what's installed
                if (rest is [var have, var available, "winget"] && (have == "Unknown" || VersionText.IsMatch(have)) && VersionText.IsMatch(available))
                    versions.Add(available);
            }
            if (versions.Count == 1) found[id] = versions.First();
        }
        return found;
    }

    // ---- Doing it ---------------------------------------------------------------------------

    static string? Script(string folder, string name)
    {
        if (Workspace.Source is not { } source) return null;
        var path = Path.Combine(source, folder, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Runs scripts\update-all.ps1 in its own window (it closes and reopens Orpheus). Returns why not, or null.</summary>
    public static string? RunUpdate(string root)
    {
        if (Script("scripts", "update-all.ps1") is not { } script) return "Orpheus's source folder isn't on this PC, so there's no update script to run.";
        if (PathSafety.IsRemote(root) || !Directory.Exists(root)) return "That folder isn't there.";
        return Cli.OpenWindow("-NoExit", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Root", Path.TrimEndingDirectorySeparator(root));
    }

    /// <summary>Installs or updates one of the tools in workspace.json with winget, which asks you before anything it needs to.</summary>
    public static string? InstallTool(string id)
    {
        var tool = Load().Item2.FirstOrDefault(t => t.Winget == id);
        if (tool == null) return "That isn't one of the tools Orpheus uses.";
        if (Cli.Find("winget.exe") is not { } winget) return "winget isn't available on this PC (it comes with App Installer from the Microsoft Store).";
        // Some tools need to be told which parts to install (the C++ Build Tools).
        var extra = tool.Override.Length > 0 ? " --override " + Cli.Quote(tool.Override) : "";
        return Cli.OpenWindow("-NoExit", "-NoProfile", "-Command", $"& {Cli.Quote(winget)} install -e --id {tool.Winget}{extra}");
    }

    /// <summary>Runs setup\setup.ps1 in its own window, where you choose the projects.</summary>
    public static string? InstallProjects()
    {
        if (Script("setup", "setup.ps1") is not { } script || Path.GetDirectoryName(Workspace.Source) is not { } root)
            return "Orpheus's source folder isn't on this PC, so there's no setup script to run.";
        return Cli.OpenWindow("-NoExit", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Root", root);
    }
}
