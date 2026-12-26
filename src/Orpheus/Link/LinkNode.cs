using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Orpheus.Link;

/// <summary>A module as the link sees it. Running includes starting.</summary>
public sealed record LinkModule(string Id, string Name, string Project, bool Running);

public sealed class LinkPeer
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public int Port { get; set; }
    /// <summary>SHA-256 of the key the other PC shows us. The key itself isn't kept.</summary>
    public string TheirKeyHash { get; set; } = "";
    /// <summary>The key we show the other PC, encrypted for this Windows account.</summary>
    public string OurKey { get; set; } = "";
    public DateTime PairedAt { get; set; }
    public DateTime? LastSeen { get; set; }
}

public sealed class LinkLogEntry
{
    public DateTime At { get; set; }
    public string Module { get; set; } = "";
    /// <summary>received, sent, kept, restored or failed.</summary>
    public string What { get; set; } = "";
    public string Pc { get; set; } = "";
    public long Bytes { get; set; }
    public long FromVersion { get; set; }
    public long ToVersion { get; set; }
    public string Note { get; set; } = "";
}

/// <summary>link.json: belongs to this PC only, so it lives in the local data folder and is never part of a settings backup.</summary>
public sealed class LinkState
{
    public bool Enabled { get; set; }
    public string PcId { get; set; } = "";
    public string PcName { get; set; } = "";
    public int Port { get; set; } = LinkNode.DefaultPort;
    public bool ShareOllama { get; set; }
    /// <summary>The paired PC whose models the Local AI page uses; empty = this PC's.</summary>
    public string OllamaFrom { get; set; } = "";
    /// <summary>Modules switched on or off by hand; the rest follow <see cref="LinkNode.SyncsByDefault"/>.</summary>
    public Dictionary<string, bool> Sync { get; set; } = new();
    /// <summary>Show paired PCs this PC's Night Shift jobs, and hold a waiting job here that one of them already has.</summary>
    public bool ShareJobs { get; set; } = true;
    public List<HeldJob> HeldJobs { get; set; } = new();
    public List<LinkPeer> Peers { get; set; } = new();
    public List<LinkLogEntry> Log { get; set; } = new();
}

/// <summary>One PC's copy of one module's data.</summary>
public sealed class CopyInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The data folder's name (".x_data"), or empty.</summary>
    public string Folder { get; set; } = "";
    public long Version { get; set; }
    public string LastPc { get; set; } = "";
    public string Hash { get; set; } = "";
    public Dictionary<string, long> SyncedFrom { get; set; } = new();
    public long Bytes { get; set; }
    public int Files { get; set; }
    public DateTime Modified { get; set; }
    public bool Running { get; set; }
}

public sealed class HelloInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string OrpheusVersion { get; set; } = "";
    public bool Ollama { get; set; }
    public List<CopyInfo> Modules { get; set; } = new();
}

public sealed class PairMessage
{
    public string Code { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public int Port { get; set; }
    public string Key { get; set; } = "";
}

/// <summary>How two copies compare.</summary>
public enum LinkCompare
{
    /// <summary>The same data, or neither side has any.</summary>
    Same,
    /// <summary>Only the other PC's copy changed: take it.</summary>
    TheirsNewer,
    /// <summary>Only this PC's copy changed: the other PC takes it when it opens the module.</summary>
    OursNewer,
    /// <summary>Both changed since they last matched: the owner chooses.</summary>
    Conflict,
    /// <summary>These two PCs have never matched on this module: the owner confirms once.</summary>
    FirstSync,
}

public enum LinkChoice { Later, KeepOurs, TakeTheirs }

public enum LinkOutcomeKind { Off, UpToDate, Received, Offline, OpenThere, NeedsChoice, Failed }

public sealed record LinkOutcome(LinkOutcomeKind Kind, LinkPeer? Peer = null, string Detail = "")
{
    public CopyInfo? Ours { get; init; }
    public CopyInfo? Theirs { get; init; }
    public LinkCompare Compare { get; init; }
}

/// <summary>
/// One PC's end of the link: its state, the endpoints it answers, and the syncing it does. It knows nothing about
/// Orpheus's windows, so tests can run two of them side by side on loopback.
/// </summary>
public sealed partial class LinkNode : IDisposable
{
    public const int DefaultPort = 47811;
    public const string KeyHeader = "X-Orpheus-Link-Key";
    static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);
    const int CodeTries = 5, LogSize = 200;

    /// <summary>Modules whose data describes the PC it's on (its security state), so copying it over starts off.</summary>
    static readonly HashSet<string> PerPcModules = ["guardian", "privacy"];

    static readonly HashSet<string> OllamaGet = ["/api/version", "/api/tags", "/api/ps"];
    static readonly HashSet<string> OllamaPost = ["/api/chat", "/api/generate", "/api/embed", "/api/embeddings", "/api/show"];

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")] private static partial Regex ModuleId();
    [GeneratedRegex("^[0-9a-f]{32}$")] private static partial Regex PcId();
    [GeneratedRegex("^[0-9A-F]{64}$")] private static partial Regex Key();

    readonly string _dir;
    readonly string _version;
    readonly Func<Task<IReadOnlyList<LinkModule>>> _modules;
    readonly Lock _lock = new();
    readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();
    readonly ConcurrentDictionary<string, (string Fingerprint, CopyInfo Info)> _measured = new();
    readonly ConcurrentDictionary<string, DateTime> _offlineUntil = new();
    readonly HttpClient _http;
    (string Hash, DateTime Expires, int Tries)? _code;
    LinkHttpServer? _server;

    public LinkState State { get; }
    /// <summary>Tests move this forward to check that codes run out.</summary>
    public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;
    public Uri OllamaBase { get; set; } = new("http://127.0.0.1:11434");
    public string BackupRoot => Path.Combine(_dir, "link-backups");
    public bool Listening => _server != null;
    public IPAddress? ListenAddress => _server?.Address;
    public int ListenPort => _server?.Port ?? 0;

    /// <summary>State, peers or the log changed. Raised on any thread.</summary>
    public event Action? Changed;
    /// <summary>Another PC used our code and is now paired.</summary>
    public event Action<LinkPeer>? Paired;

    public LinkNode(string dir, string orpheusVersion, Func<Task<IReadOnlyList<LinkModule>>> modules)
    {
        _dir = dir;
        _version = orpheusVersion;
        _modules = modules;
        State = LoadState();
        // No proxy and no redirects: requests carry the key and go straight to the paired PC or nowhere.
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(2) })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    // ---------- state ----------

    string StatePath => Path.Combine(_dir, "link.json");

    LinkState LoadState()
    {
        LinkState? s = null;
        try { if (File.Exists(StatePath)) s = JsonSerializer.Deserialize<LinkState>(File.ReadAllText(StatePath), LinkData.Json); }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            try { File.Copy(StatePath, StatePath + ".broken", true); } catch (IOException) { }
        }
        s ??= new LinkState();
        s.Sync ??= new();
        s.Peers ??= new();
        s.Log ??= new();
        s.HeldJobs ??= new();
        if (!PcId().IsMatch(s.PcId ?? "")) s.PcId = Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(s.PcName)) s.PcName = Environment.MachineName;
        if (s.Port is < 1024 or > 65535) s.Port = DefaultPort;
        return s;
    }

    /// <summary>Changes the state under the lock and saves it.</summary>
    public void Update(Action<LinkState> change)
    {
        lock (_lock)
        {
            change(State);
            try
            {
                Directory.CreateDirectory(_dir);
                File.WriteAllText(StatePath + ".tmp", JsonSerializer.Serialize(State, LinkData.Json));
                File.Move(StatePath + ".tmp", StatePath, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Changed?.Invoke();
    }

    public List<LinkPeer> Peers { get { lock (_lock) return State.Peers.ToList(); } }
    public List<LinkLogEntry> Log { get { lock (_lock) return State.Log.ToList(); } }

    /// <summary>
    /// Night Shift's data folder is never copied, whatever the settings say: a copied queue would run every job twice, and its
    /// runner uses the folder even while the module is closed. Its jobs are shared instead (LinkJobs.cs).
    /// </summary>
    public static bool CanSync(string moduleId) => moduleId != NightShift;
    public static bool SyncsByDefault(string moduleId) => CanSync(moduleId) && !PerPcModules.Contains(moduleId);
    public bool Syncs(string moduleId) { if (!CanSync(moduleId)) return false; lock (_lock) return State.Sync.TryGetValue(moduleId, out var on) ? on : SyncsByDefault(moduleId); }

    void AddLog(LinkLogEntry e) => Update(s =>
    {
        e.At = DateTime.Now;
        s.Log.Insert(0, e);
        if (s.Log.Count > LogSize) s.Log.RemoveRange(LogSize, s.Log.Count - LogSize);
    });

    // ---------- this PC's copies ----------

    async Task<LinkModule?> FindModule(string id) =>
        ModuleId().IsMatch(id) ? (await _modules().ConfigureAwait(false)).FirstOrDefault(m => m.Id == id) : null;

    async Task<T> WithGate<T>(string id, Func<Task<T>> work)
    {
        var gate = _gates.GetOrAdd(id, _ => new SemaphoreSlim(1));
        await gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(work).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    Task<T> WithGate<T>(string id, Func<T> work) => WithGate(id, () => Task.FromResult(work()));

    /// <summary>Modules whose folder is held by someone who is talking to another PC.</summary>
    readonly ConcurrentDictionary<string, bool> _asking = new();

    /// <summary><see cref="WithGate{T}(string, Func{Task{T}})"/> for work that asks another PC while it holds the folder.</summary>
    Task<T> WithGateAsking<T>(string id, Func<Task<T>> work) => WithGate(id, async () =>
    {
        _asking[id] = true;
        try { return await work().ConfigureAwait(false); }
        finally { _asking.TryRemove(id, out _); }
    });

    /// <summary>
    /// <see cref="Local"/> for answering another PC. While this PC is itself asking about the module, what's recorded
    /// instead: otherwise two PCs fetching from each other at once would each wait for the other to answer.
    /// </summary>
    async Task<CopyInfo> LocalOrStored(LinkModule m)
    {
        var gate = _gates.GetOrAdd(m.Id, _ => new SemaphoreSlim(1));
        while (!await gate.WaitAsync(100).ConfigureAwait(false))
            if (_asking.ContainsKey(m.Id)) return Stored(m);
        try { return await Task.Run(() => Local(m)).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    static string? FolderOf(LinkModule m) => LinkData.FindFolder(m.Project, m.Id);
    public string BackupDir(string moduleId) => Path.Combine(BackupRoot, moduleId);

    /// <summary>
    /// Working space for a module: on the same drive as its data, so swapping is a rename, and never inside its
    /// project, where a half-finished copy could end up in git.
    /// </summary>
    string WorkDir(LinkModule m)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(m.Project))!;
        return string.Equals(root, Path.GetPathRoot(Path.GetFullPath(_dir)), StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(_dir, "link-work", m.Id)
            : Path.Combine(root, ".orpheus-link-work", m.Id);
    }

    string TempDir(LinkModule m) => Path.Combine(WorkDir(m), "tmp");
    string Parking(LinkModule m) => Path.Combine(WorkDir(m), "old");

    /// <summary>What's recorded, without looking at the files (for a module that's running and changing them).</summary>
    static CopyInfo Stored(LinkModule m)
    {
        var folder = FolderOf(m);
        var meta = folder == null ? new LinkMeta() : LinkData.ReadMeta(folder);
        return Describe(m, folder, meta);
    }

    static CopyInfo Describe(LinkModule m, string? folder, LinkMeta meta) => new()
    {
        Id = m.Id, Name = m.Name, Folder = folder == null ? "" : Path.GetFileName(folder), Version = meta.Version, LastPc = meta.LastPc,
        Hash = meta.Hash, SyncedFrom = new(meta.SyncedFrom), Running = m.Running,
    };

    /// <summary>
    /// This PC's copy, after noticing any change since last time: a different hash means version + 1, made by this PC.
    /// Call only while the module isn't writing (stopped, or about to start) and inside its gate.
    /// </summary>
    CopyInfo Local(LinkModule m)
    {
        LinkData.Recover(m.Project, Parking(m));
        var folder = FolderOf(m);
        if (folder == null) return Describe(m, null, new LinkMeta());
        var meta = LinkData.ReadMeta(folder);
        var print = LinkData.Fingerprint(folder);
        if (_measured.TryGetValue(m.Id, out var known) && known.Fingerprint == print && known.Info.Version == meta.Version && known.Info.Hash == meta.Hash)
        {
            var again = Describe(m, folder, meta);
            (again.Bytes, again.Files, again.Modified) = (known.Info.Bytes, known.Info.Files, known.Info.Modified);
            return again;
        }
        var (hash, files, bytes, modified) = LinkData.Measure(folder, TempDir(m));
        // An emptied folder is "nothing here", never a new version: it must not replace real data on the other PC.
        if (files == 0) return Describe(m, folder, new LinkMeta { SyncedFrom = meta.SyncedFrom });
        if (hash != meta.Hash)
        {
            meta.Version++;
            meta.Hash = hash;
            meta.LastPc = State.PcName;
            LinkData.WriteMeta(folder, meta);
        }
        var info = Describe(m, folder, meta);
        (info.Bytes, info.Files, info.Modified) = (bytes, files, modified);
        _measured[m.Id] = (LinkData.Fingerprint(folder), info);
        return info;
    }

    /// <summary>After a module stops: gives its data a new version if it changed.</summary>
    public async Task NoteStopped(string moduleId)
    {
        if (!Syncs(moduleId)) return;
        await WithGate(moduleId, async () =>
        {
            if (await FindModule(moduleId).ConfigureAwait(false) is { Running: false } m) Local(m);
            return true;
        }).ConfigureAwait(false);
    }

    // ---------- backups ----------

    public List<FileInfo> Backups(string moduleId) => Directory.Exists(BackupDir(moduleId))
        ? new DirectoryInfo(BackupDir(moduleId)).GetFiles("*.zip").OrderByDescending(f => f.Name, StringComparer.Ordinal).ToList() : [];

    /// <summary>Puts a backup back (the current copy is backed up first). It counts as a change made on this PC. Throws if it can't.</summary>
    public Task RestoreBackup(string moduleId, string zip) => WithGate(moduleId, async () =>
    {
        var m = await FindModule(moduleId).ConfigureAwait(false) ?? throw new IOException("That module isn't in Orpheus any more.");
        if (m.Running) throw new IOException($"Stop {m.Name} first.");
        var folder = FolderOf(m) ?? throw new IOException($"{m.Name} has no data folder yet. Open it once first.");
        var ours = Local(m);
        var staged = Path.Combine(WorkDir(m), "new");
        try
        {
            LinkData.DeleteFolder(staged);
            Directory.CreateDirectory(staged);
            LinkData.ExtractBackup(zip, staged);
            LinkData.WriteMeta(staged, LinkData.ReadMeta(folder));
            LinkData.Backup(folder, BackupDir(m.Id), ours.Version);
            LinkData.Swap(folder, staged, Path.Combine(Parking(m), Path.GetFileName(folder)));
        }
        finally { LinkData.DeleteFolder(staged); }
        _measured.TryRemove(m.Id, out _);
        var now = Local(m);
        AddLog(new LinkLogEntry { Module = m.Name, What = "restored", Bytes = now.Bytes, FromVersion = ours.Version, ToVersion = now.Version, Note = Path.GetFileName(zip) });
        return true;
    });

    public void Dispose()
    {
        StopListening();
        _http.Dispose();
    }
}
