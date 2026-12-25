using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orpheus.Link;

/// <summary>One Night Shift job as the other PC sees it: enough to recognise it and follow it, never its prompt.</summary>
public sealed class LinkJob
{
    public long Id { get; set; }
    public string Title { get; set; } = "";
    /// <summary>The project folder's name, without its path.</summary>
    public string Project { get; set; } = "";
    public string Kind { get; set; } = "";
    /// <summary>Night Shift's own word: queued, running, paused, waiting_limit or done.</summary>
    public string Status { get; set; } = "";
    public string Progress { get; set; } = "";
    public long Created { get; set; }
    public long Finished { get; set; }
    /// <summary>The same on both PCs for the same work; empty if the job is never a duplicate (see <see cref="LinkJobs.KeyOf"/>).</summary>
    public string Key { get; set; } = "";

    public bool Started => Status is "running" or "paused" or "waiting_limit";
}

public sealed class LinkJobList
{
    public List<LinkJob> Jobs { get; set; } = new();
}

/// <summary>What a paired PC last said about its jobs. Problem says why there's nothing newer.</summary>
public sealed record PeerJobs(string PeerId, string Pc, IReadOnlyList<LinkJob> Jobs, DateTime? At, string Problem);

/// <summary>A waiting job moved to Ideas here because the other PC has the same one.</summary>
public sealed class HeldJob
{
    public long Id { get; set; }
    /// <summary>With the id, tells this job from a later one that got the same number.</summary>
    public long Created { get; set; }
    public string Title { get; set; } = "";
    public string Pc { get; set; } = "";
    public DateTime At { get; set; }
}

public enum JobClash { None, StartedThere, QueuedThereFirst, DoneThere, RunningOnBoth }

/// <summary>Reading Night Shift's job list and deciding which PC does a job both have. No networking, no UI.</summary>
public static class LinkJobs
{
    const int MaxJobs = 300, MaxDone = 50;
    static readonly TimeSpan DoneFor = TimeSpan.FromDays(14);

    /// <summary>Jobs Night Shift makes for its own upkeep. They have the same title everywhere but are about the PC they're on.</summary>
    static readonly HashSet<string> Upkeep =
    [
        "check which ideas are still needed", "summarise past research into insights",
        "suggest local model jobs local model", "suggest local model jobs claude",
    ];

    /// <summary>A title reduced to its words, by the rule Night Shift uses to spot a repeated job.</summary>
    static string TitleKey(string title)
    {
        title = title.Trim();
        if (title.StartsWith("Research:", StringComparison.Ordinal)) title = title["Research:".Length..];
        var sb = new StringBuilder();
        foreach (var c in title.ToLowerInvariant())
            if (char.IsLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// What makes two jobs the same work: the project and the title. Local-model jobs often share a title ("Summarise
    /// notes"), so what they were given has to match too. Follow-ups to a decision belong to one PC and never match.
    /// </summary>
    static string KeyOf(string kind, string project, string title, JsonNode? local)
    {
        var words = TitleKey(title);
        if (words.Length == 0 || Upkeep.Contains(words) || kind is not ("task" or "local")) return "";
        var text = string.Join('\n', kind, project.ToLowerInvariant(), words, kind == "local" ? local?.ToJsonString() ?? "" : "");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>The jobs worth telling the other PC about, from Night Shift's `list --json` (or /api/jobs).</summary>
    public static List<LinkJob> Read(JsonArray all, DateTimeOffset now)
    {
        static string S(JsonNode j, string k) => j[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        static long N(JsonNode j, string k) => j[k] is JsonValue v && v.TryGetValue<long>(out var n) ? n : 0;
        long since = (now - DoneFor).ToUnixTimeSeconds();
        var list = new List<LinkJob>();
        foreach (var j in all.OfType<JsonObject>())
        {
            var job = new LinkJob
            {
                Id = N(j, "id"), Title = Clean(S(j, "title"), 200), Kind = Clean(S(j, "kind_name"), 40), Status = S(j, "status"),
                Project = Clean(Path.GetFileName(S(j, "repo").Replace('/', '\\').TrimEnd('\\')), 80),
                Progress = Clean(S(j, "progress"), 200), Created = N(j, "created_at"), Finished = N(j, "finished_at"),
            };
            // "sent" jobs are on the other PC already, and are listed there.
            if (!(job.Status == "queued" || job.Started || job.Status == "done" && job.Finished >= since)) continue;
            job.Key = KeyOf(S(j, "kind"), job.Project, S(j, "title"), j["local"]);
            list.Add(job);
        }
        return Trim(list);
    }

    /// <summary>A list from the other PC, cut down to what's expected of it.</summary>
    public static List<LinkJob> Received(LinkJobList? list) => Trim((list?.Jobs ?? new()).Where(j => j != null).Select(j => new LinkJob
    {
        Id = j.Id, Title = Clean(j.Title, 200), Kind = Clean(j.Kind, 40), Status = Clean(j.Status, 20), Project = Clean(j.Project, 80),
        Progress = Clean(j.Progress, 200), Created = j.Created, Finished = j.Finished, Key = Clean(j.Key, 64),
    }).Where(j => j.Status is "queued" or "done" || j.Started));

    static List<LinkJob> Trim(IEnumerable<LinkJob> jobs)
    {
        var all = jobs.ToList();
        return all.Where(j => j.Status != "done").Take(MaxJobs)
            .Concat(all.Where(j => j.Status == "done").OrderByDescending(j => j.Finished).Take(MaxDone)).ToList();
    }

    static string Clean(string? s, int max) => new((s ?? "").Where(c => !char.IsControl(c)).Take(max).ToArray());

    /// <summary>
    /// Whether one of our jobs is already being taken care of on the other PC. Both PCs apply this to the same facts and
    /// reach opposite answers, so exactly one of them holds its copy: a started job beats a waiting one, and of two
    /// waiting ones the older stays (then the lower PC id).
    /// </summary>
    public static (JobClash Clash, LinkJob? Theirs) Compare(LinkJob ours, string ourPc, IReadOnlyList<LinkJob> theirs, string theirPc)
    {
        if (ours.Key.Length == 0) return default;
        var same = theirs.Where(t => t.Key == ours.Key).ToList();
        if (ours.Started) return same.FirstOrDefault(t => t.Status == "running") is { } both && ours.Status == "running" ? (JobClash.RunningOnBoth, both) : default;
        if (ours.Status != "queued") return default;
        if (same.FirstOrDefault(t => t.Started) is { } started) return (JobClash.StartedThere, started);
        if (same.FirstOrDefault(t => t.Status == "queued" && (t.Created < ours.Created || t.Created == ours.Created && string.CompareOrdinal(theirPc, ourPc) < 0)) is { } first)
            return (JobClash.QueuedThereFirst, first);
        // Done there after it was queued here: while the PCs couldn't reach each other, say.
        return same.FirstOrDefault(t => t.Status == "done" && t.Finished >= ours.Created) is { } done ? (JobClash.DoneThere, done) : default;
    }
}

// Night Shift jobs over the link: each PC reads the other's list, and changes only its own queue.
public sealed partial class LinkNode
{
    const string NightShift = "nightshift";
    const int HeldSize = 300;

    readonly SemaphoreSlim _jobsGate = new(1);
    readonly Dictionary<string, PeerJobs> _peerJobs = new();
    readonly HashSet<string> _told = new();

    /// <summary>Reads this PC's Night Shift jobs. Null (or a null answer) means Night Shift can't be asked here.</summary>
    public Func<Task<List<LinkJob>?>>? OwnJobs { get; set; }
    /// <summary>Moves a waiting job to Ideas, so it won't run. False if it couldn't (it may have started).</summary>
    public Func<long, Task<bool>>? HoldJob { get; set; }

    /// <summary>The same job is on both PCs. Raised once per job, on any thread; the bool says whether it was held here.</summary>
    public event Action<LinkJob, LinkPeer, JobClash, bool>? JobClashed;
    /// <summary>What the other PCs are doing was refreshed. Raised on any thread.</summary>
    public event Action? JobsChanged;

    public List<PeerJobs> OtherJobs { get { lock (_lock) return State.ShareJobs ? _peerJobs.Values.Where(p => State.Peers.Any(x => x.Id == p.PeerId)).ToList() : []; } }

#if DEBUG
    /// <summary>Capture tool: made-up jobs on another PC.</summary>
    internal void ShowJobsForTest(PeerJobs p) { lock (_lock) _peerJobs[p.PeerId] = p; }
#endif

    public HeldJob? HeldFor(long id, long created) { lock (_lock) return State.HeldJobs.FirstOrDefault(h => h.Id == id && h.Created == created); }

    async Task<LinkResponse> SendJobs()
    {
        if (!State.ShareJobs) throw new LinkHttpException(403, "That PC isn't sharing its Night Shift jobs.");
        var jobs = OwnJobs == null ? null : await OwnJobs().ConfigureAwait(false);
        return jobs == null ? throw new LinkHttpException(503, "Night Shift isn't available on that PC.") : LinkResponse.Json(new LinkJobList { Jobs = jobs });
    }

    /// <summary>Refreshes the other PCs' jobs and holds any waiting job here that one of them already has.</summary>
    public async Task SyncJobs(CancellationToken ct = default)
    {
        if (!State.Enabled || !State.ShareJobs || Peers.Count == 0) return;
        await _jobsGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var peer in Peers)
            {
                // Ours first, then theirs: a job being sent from there leaves their list before it reaches ours, so it's
                // never seen on both and held by mistake.
                var ours = OwnJobs == null ? null : await OwnJobs().ConfigureAwait(false);
                var (theirs, problem) = await FetchJobs(peer, ct).ConfigureAwait(false);
                lock (_lock)
                    _peerJobs[peer.Id] = theirs != null ? new PeerJobs(peer.Id, peer.Name, theirs, DateTime.UtcNow, "")
                        : _peerJobs.TryGetValue(peer.Id, out var old) ? old with { Pc = peer.Name, Problem = problem } : new PeerJobs(peer.Id, peer.Name, [], null, problem);
                if (ours == null || theirs == null) continue;
                foreach (var job in ours) await Settle(job, peer, theirs).ConfigureAwait(false);
            }
        }
        finally { _jobsGate.Release(); }
        JobsChanged?.Invoke();
    }

    async Task Settle(LinkJob job, LinkPeer peer, List<LinkJob> theirs)
    {
        var (clash, _) = LinkJobs.Compare(job, State.PcId, theirs, peer.Id);
        if (clash == JobClash.None) return;
        var key = $"{job.Id}:{job.Created}";
        if (clash == JobClash.RunningOnBoth)
        {
            if (_told.Add(key)) JobClashed?.Invoke(job, peer, clash, false);
            return;
        }
        // Held once before and waiting again: you put it back, so it runs.
        if (HeldFor(job.Id, job.Created) != null) return;
        bool held = HoldJob != null && await HoldJob(job.Id).ConfigureAwait(false);
        if (held)
            Update(s =>
            {
                s.HeldJobs.Insert(0, new HeldJob { Id = job.Id, Created = job.Created, Title = job.Title, Pc = peer.Name, At = DateTime.UtcNow });
                if (s.HeldJobs.Count > HeldSize) s.HeldJobs.RemoveRange(HeldSize, s.HeldJobs.Count - HeldSize);
            });
        // Not held: tried again next time, but said only once.
        if (_told.Add(key + (held ? ":held" : ":not"))) JobClashed?.Invoke(job, peer, clash, held);
    }

    async Task<(List<LinkJob>? Jobs, string Problem)> FetchJobs(LinkPeer peer, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            using var resp = await Get(peer, "/link/nightshift/jobs", cts.Token).ConfigureAwait(false);
            var text = await ReadText(resp, cts.Token).ConfigureAwait(false);
            if (resp.StatusCode == HttpStatusCode.NotFound) return (null, "Orpheus there is an older version. Update it to share jobs.");
            if (!resp.IsSuccessStatusCode) return (null, ErrorIn(text) ?? $"It answered {(int)resp.StatusCode}.");
            return (LinkJobs.Received(JsonSerializer.Deserialize<LinkJobList>(text, LinkData.Json)), "");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (JsonException) { return (null, "Its answer couldn't be read."); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException) { return (null, "It can't be reached right now."); }
    }
}
