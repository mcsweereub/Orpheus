using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Orpheus.Services;

namespace Orpheus.LocalAi;

/// <summary>
/// Night Shift's command line (bin\nightshift.exe): queue a job, list the queue, run a job now, list local models.
/// Every value is passed as its own argument (ArgumentList, no shell), so nothing typed in a title or prompt
/// can become part of a command. The commands are documented in Night Shift's README ("Local models").
/// </summary>
public static class NightShiftCli
{
    /// <summary>Who queued the job, as Night Shift records it. Starts with "you (" so the owner's own rules apply.</summary>
    public const string Origin = "you (Orpheus)";

    public const string DefaultFolder = @"C:\Code\PersonalApps\NightShift";

    /// <summary>The local task types Night Shift's worker knows.</summary>
    public static readonly string[] LocalTasks = { "summarise", "extract", "classify", "research" };

    /// <summary>Capture tool: pretend this is installed, and never run it.</summary>
    public static string? TestExe { get; set; }

    /// <summary>nightshift.exe: from the Night Shift module's folder if it's added to Orpheus, else the usual place.</summary>
    public static string? FindExe()
    {
        if (TestExe != null) return TestExe;
        var folders = ConfigService.Current.Modules
            .Where(m => m.Id.Contains("nightshift", StringComparison.OrdinalIgnoreCase) || m.Name.Replace(" ", "").Contains("NightShift", StringComparison.OrdinalIgnoreCase))
            .Select(m => m.Folder)
            .Append(DefaultFolder);
        foreach (var f in folders)
        {
            if (string.IsNullOrWhiteSpace(f) || PathSafety.IsRemote(f)) continue;
            var exe = Path.Combine(f, "bin", "nightshift.exe");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }

    public sealed record Result(int Code, string Out, string Err)
    {
        public bool Ok => Code == 0;
        public string Message => (Ok ? Out : Err.Length > 0 ? Err : Out).Trim();
    }

    /// <summary>Runs nightshift.exe with these arguments on a worker thread (never the UI thread).</summary>
    public static Task<Result> Run(IEnumerable<string> args, TimeSpan? timeout = null) => Task.Run(async () =>
    {
        if (TestExe != null) return new Result(1, "", "Night Shift isn't run in capture mode.");
        if (FindExe() is not { } exe) return new Result(1, "", "Night Shift isn't installed.");
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(psi)!;
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(60));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch (InvalidOperationException) { }
                return new Result(1, "", "Night Shift didn't answer in time.");
            }
            return new Result(p.ExitCode, await outTask, await errTask);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new Result(1, "", "Couldn't run Night Shift: " + ex.Message);
        }
    });

    /// <summary>Every job, as Night Shift's page sees it (`list --json`).</summary>
    public static async Task<(JsonArray? Jobs, string? Error)> List()
    {
        var r = TestExe != null ? new Result(0, SampleList, "") : await Run(new[] { "list", "--json" });
        if (!r.Ok) return (null, r.Message);
        try { return (JsonNode.Parse(r.Out) as JsonArray, null); }
        catch (System.Text.Json.JsonException) { return (null, "This Night Shift can't list jobs as JSON yet (it needs the local worker update)."); }
    }

    /// <summary>Night Shift's view of the local models (`models --json`), or why there isn't one (e.g. an older Night Shift).</summary>
    public static async Task<(JsonNode? View, string? Error)> Models()
    {
        var r = TestExe != null ? new Result(0, SampleModels, "") : await Run(new[] { "models", "--json" });
        if (!r.Ok) return (null, r.Message.Length > 0 ? r.Message : "This Night Shift has no local worker yet.");
        try { return (JsonNode.Parse(r.Out), null); }
        catch (System.Text.Json.JsonException) { return (null, "This Night Shift has no local worker yet."); }
    }

    // Capture tool: what `list --json` and `models --json` print (shapes from Night Shift's server.rs and local.rs).
    const string SampleList = """
        [{"id":71,"title":"Orpheus: Local AI page","status":"running","kind":"build","kind_name":"build","model_effective":"claude-opus-5-6","repo":"C:\\Code\\Orpheus"},
         {"id":74,"title":"Summarise this week's notes","status":"queued","kind":"local","kind_name":"local summarise","model_effective":"local model, picked when it runs","abliterated":false,"repo":""},
         {"id":75,"title":"Sort receipts by type","status":"queued","kind":"local","kind_name":"local classify","model_effective":"huihui_ai/qwen3.5-abliterated:9b","abliterated":true,"repo":""},
         {"id":73,"title":"Informant: Find a Tender source","status":"idea","kind":"build","kind_name":"build","model_effective":"claude-sonnet-5-6","repo":"C:\\Code\\PersonalApps\\Informant"},
         {"id":69,"title":"Compare energy tariffs","status":"done","kind":"local","kind_name":"local research","model_effective":"gemma4:26b","abliterated":false,"finished_at":1797800000,"repo":""}]
        """;
    const string SampleModels = """
        {"ollama":{"ok":true,"version":"0.13.4"},"models":[{"name":"gemma4:26b"},{"name":"qwen3.5:4b"},{"name":"gemma4:e4b"},{"name":"huihui_ai/qwen3.5-abliterated:9b"}]}
        """;

    public static Task<Result> RunNow(long id) => Run(new[] { "run", id.ToString(System.Globalization.CultureInfo.InvariantCulture) });

    /// <summary>A Claude job: `add --repo --title --prompt --origin`.</summary>
    public static Task<Result> AddClaude(string repo, string title, string prompt) =>
        Run(new[] { "add", "--repo", repo, "--title", title, "--prompt", prompt, "--origin", Origin });

    /// <summary>What a local job needs, depending on its task type.</summary>
    public sealed class LocalJob
    {
        public string Task { get; set; } = "summarise";
        public string Title { get; set; } = "";
        public string Repo { get; set; } = "";
        /// <summary>The text to work on (summarise, extract, classify) or the question (research).</summary>
        public string Text { get; set; } = "";
        public string Instructions { get; set; } = "";
        public int MaxWords { get; set; }
        /// <summary>extract: "merchant:string,total:number".</summary>
        public string Fields { get; set; } = "";
        /// <summary>classify: "bill,delivery,personal".</summary>
        public string Labels { get; set; } = "";
        /// <summary>research: "wikipedia,arxiv,..." (empty = Night Shift's default).</summary>
        public string Sources { get; set; } = "";
        /// <summary>efficient or uncensored.</summary>
        public string Profile { get; set; } = "efficient";
        /// <summary>A specific model tag (empty = the profile picks).</summary>
        public string Model { get; set; } = "";
        public bool RunNow { get; set; }
    }

    public static List<string> LocalArgs(LocalJob j)
    {
        var a = new List<string> { "add", "--local", j.Task, "--title", j.Title, "--origin", Origin, "--profile", j.Profile, "--json" };
        if (j.Repo.Length > 0) a.AddRange(new[] { "--repo", j.Repo });
        if (j.Task == "research") a.AddRange(new[] { "--question", j.Text });
        else a.AddRange(new[] { "--text", j.Text });
        if (j.Instructions.Length > 0) a.AddRange(new[] { "--instructions", j.Instructions });
        if (j.Task == "summarise" && j.MaxWords > 0) a.AddRange(new[] { "--max-words", j.MaxWords.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        if (j.Task == "extract") a.AddRange(new[] { "--fields", j.Fields });
        if (j.Task == "classify") a.AddRange(new[] { "--labels", j.Labels });
        if (j.Task == "research" && j.Sources.Length > 0) a.AddRange(new[] { "--sources", j.Sources });
        if (j.Model.Length > 0) a.AddRange(new[] { "--model", j.Model });
        if (j.RunNow) a.Add("--run");
        return a;
    }

    public static Task<Result> AddLocal(LocalJob j) => Run(LocalArgs(j));

    /// <summary>Project folders (git repositories) under C:\Code, two levels deep, for the project picker.</summary>
    public static List<string> Projects(string root = @"C:\Code")
    {
        var list = new List<string>();
        void Scan(string dir, int depth)
        {
            string[] subs;
            try { subs = Directory.GetDirectories(dir); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            foreach (var d in subs)
            {
                var name = Path.GetFileName(d);
                if (name.StartsWith('.') || name is "node_modules" or "bin" or "obj" or "target") continue;
                if (Directory.Exists(Path.Combine(d, ".git")) || File.Exists(Path.Combine(d, ".git"))) list.Add(d);
                else if (depth > 1) Scan(d, depth - 1);
            }
        }
        if (Directory.Exists(root)) Scan(root, 2);
        return list.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
