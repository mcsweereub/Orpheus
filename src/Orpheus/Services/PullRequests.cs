using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Orpheus.Services;

/// <summary>
/// Open pull requests on the GitHub repositories this PC's projects come from: Orpheus's own source, each module's folder
/// and the projects beside them (one module can use another). Asked in one query through GitHub's own command line (gh), so
/// Orpheus never sees or keeps a sign-in. Titles are written by other people: they're only ever shown as text, and only
/// the addresses GitHub gave are opened.
/// </summary>
public static partial class PullRequests
{
    public const string AllUrl = "https://github.com/pulls";
    const int MaxRepos = 40;

    /// <summary>Checks and captures: gh is never run.</summary>
    public static bool TestOff { get; set; }

    /// <summary>Opens a page in the browser. Checks swap it to see what would have opened.</summary>
    public static Action<string> Browser { get; set; } = Launcher.OpenWebPage;

    [GeneratedRegex(@"^(?:(?:https|ssh)://(?:[^/@\s]+@)?github\.com(?::\d+)?/|[^/@\s:]+@github\.com:)([^/\s]+)/([^/\s]+?)(?:\.git)?/?$", RegexOptions.IgnoreCase)]
    private static partial Regex RemoteRx();
    [GeneratedRegex(@"^[A-Za-z0-9_.-]+\z")] private static partial Regex NameRx(); // they go into the query as they are

    /// <summary>The GitHub repository "origin" points at, from the text of .git/config.</summary>
    public static (string Owner, string Name)? Remote(string config)
    {
        bool origin = false;
        foreach (var raw in config.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith('[')) { origin = line == "[remote \"origin\"]"; continue; }
            if (!origin || line.Split('=', 2) is not [var key, var url] || key.Trim() != "url") continue;
            var m = RemoteRx().Match(url.Trim().Trim('"'));
            return m.Success && NameRx().IsMatch(m.Groups[1].Value) && NameRx().IsMatch(m.Groups[2].Value) ? (m.Groups[1].Value, m.Groups[2].Value) : null;
        }
        return null;
    }

    /// <summary>A folder's repository. A .git file (a worktree or submodule) is left alone: its project is read where it lives.</summary>
    static (string Owner, string Name)? RepoIn(string folder)
    {
        if (PathSafety.IsRemote(folder)) return null;
        try
        {
            var config = new FileInfo(Path.Combine(folder, ".git", "config"));
            return config.Exists && config.Length < 1 << 20 ? Remote(File.ReadAllText(config.FullName)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    /// <summary>Orpheus's own first, then the modules', then their neighbours', so the limit drops the least related.</summary>
    public static List<(string Owner, string Name)> Repos(string? source, IReadOnlyList<string> modules)
    {
        var folders = new List<string>();
        if (source != null) folders.Add(source);
        folders.AddRange(modules.Where(f => !string.IsNullOrWhiteSpace(f) && !PathSafety.IsRemote(f)));
        foreach (var parent in folders.Skip(source == null ? 0 : 1).Select(f => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(f))).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            if (string.IsNullOrEmpty(parent) || PathSafety.IsRemote(parent)) continue;
            try { folders.AddRange(Directory.GetDirectories(parent).Order(StringComparer.OrdinalIgnoreCase)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return folders.Select(RepoIn).OfType<(string Owner, string Name)>()
            .DistinctBy(r => (r.Owner + "/" + r.Name).ToLowerInvariant()).Take(MaxRepos).ToList();
    }

    /// <summary>For <see cref="DashData"/>: { state, repos, list }. A failure throws, so the last answer stays.</summary>
    public static Task<JsonNode?> Read()
    {
        var modules = ConfigService.Current.Modules.Select(m => m.Folder).ToList(); // on the UI thread, where it changes
        return Task.Run(async () =>
        {
            if (FindGh() is not { } gh) return State("nogh", 0);
            var repos = Repos(Workspace.Source, modules);
            if (repos.Count == 0) return State("ok", 0);
            var (code, output, error) = await Run(gh, "api", "--hostname", "github.com", "graphql", "-f", "query=" + Query(repos));
            return (JsonNode?)Answer(code, output, error, repos);
        });
    }

    public static string Query(IReadOnlyList<(string Owner, string Name)> repos) => "query{" + string.Join(" ", repos.Select((r, i) =>
        $"r{i}:repository(owner:\"{r.Owner}\",name:\"{r.Name}\"){{pullRequests(states:OPEN,first:20,orderBy:{{field:UPDATED_AT,direction:DESC}})" +
        "{nodes{number title url isDraft createdAt author{login} reviewDecision mergeable commits(last:1){nodes{commit{statusCheckRollup{state}}}}}}}")) + "}";

    static JsonObject State(string state, int repos, IEnumerable<JsonNode>? list = null) =>
        new() { ["state"] = state, ["repos"] = repos, ["list"] = new JsonArray((list ?? []).ToArray()) };

    /// <summary>
    /// What gh printed, as the page wants it. One missing repository makes gh fail but still print the others, so whatever
    /// data came is used.
    /// </summary>
    public static JsonObject Answer(int code, string output, string error, IReadOnlyList<(string Owner, string Name)> repos)
    {
        JsonObject? all = null;
        try { all = JsonNode.Parse(output) as JsonObject; }
        catch (JsonException) { }
        var data = all?["data"] as JsonObject;
        bool any = data?.Any(r => r.Value != null) == true;
        if (!any)
        {
            var said = output + error;
            if (code == 4 || said.Contains("gh auth login") || said.Contains("HTTP 401")) return State("signin", repos.Count);
            // All gone or closed to you is an answer; a limit or an outage isn't.
            if (data == null || (all!["errors"] as JsonArray)?.Any(e => (string?)e?["type"] is not ("NOT_FOUND" or "FORBIDDEN")) == true)
                throw new HttpRequestException("GitHub didn't answer.");
        }
        var list = new List<(long At, JsonNode Row)>();
        for (int i = 0; i < repos.Count; i++)
        {
            if (data![$"r{i}"]?["pullRequests"]?["nodes"] is not JsonArray nodes) continue;
            foreach (var p in nodes.OfType<JsonObject>())
            {
                if ((string?)p["url"] is not { } url || !url.StartsWith("https://github.com/", StringComparison.Ordinal)) continue;
                var title = (string?)p["title"] ?? "";
                long at = DateTimeOffset.TryParse((string?)p["createdAt"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? t.ToUnixTimeMilliseconds() : 0;
                var checks = (string?)p["commits"]?["nodes"]?.AsArray().LastOrDefault()?["commit"]?["statusCheckRollup"]?["state"] switch
                {
                    "SUCCESS" => "pass", "FAILURE" or "ERROR" => "fail", "PENDING" or "EXPECTED" => "wait", _ => "",
                };
                list.Add((at, new JsonObject
                {
                    ["repo"] = repos[i].Name, ["n"] = (int?)p["number"] ?? 0, ["title"] = title.Length > 200 ? title[..200] + "…" : title, ["url"] = url,
                    ["draft"] = (bool?)p["isDraft"] ?? false, ["by"] = (string?)p["author"]?["login"] ?? "", ["at"] = at, ["checks"] = checks,
                    ["conflict"] = (string?)p["mergeable"] == "CONFLICTING", ["approved"] = (string?)p["reviewDecision"] == "APPROVED",
                }));
            }
        }
        return State("ok", repos.Count, list.OrderByDescending(x => x.At).Select(x => x.Row));
    }

    /// <summary>Opens a pull request the page asked for, only if it's one GitHub listed.</summary>
    public static bool Open(JsonNode? data, string url)
    {
        if (!url.StartsWith("https://github.com/", StringComparison.Ordinal) ||
            data?["list"] is not JsonArray list || !list.Any(p => (string?)p?["url"] == url)) return false;
        Browser(url);
        return true;
    }

    static string? FindGh()
    {
        var folders = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI"));
        foreach (var f in folders)
        {
            // Never one found relative to wherever Orpheus happens to be, or across the network.
            if (PathSafety.IsRemote(f) || !Path.IsPathFullyQualified(f)) continue;
            var exe = Path.Combine(f, "gh.exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }

    static async Task<(int Code, string Out, string Err)> Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["GH_PROMPT_DISABLED"] = "1";
        psi.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        try
        {
            using var p = Process.Start(psi)!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch (InvalidOperationException) { }
                throw new HttpRequestException("gh didn't answer in time.");
            }
            return (p.ExitCode, await outTask, await errTask);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            throw new InvalidOperationException("Couldn't run gh.", ex);
        }
    }
}
