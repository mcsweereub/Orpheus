using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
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

    /// <summary>Modules whose data describes the PC it's on (its queue, its security state), so copying it over would be wrong.</summary>
    static readonly HashSet<string> PerPcModules = ["nightshift", "guardian", "privacy"];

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

    public static bool SyncsByDefault(string moduleId) => !PerPcModules.Contains(moduleId);
    public bool Syncs(string moduleId) { lock (_lock) return State.Sync.TryGetValue(moduleId, out var on) ? on : SyncsByDefault(moduleId); }

    void AddLog(LinkLogEntry e) => Update(s =>
    {
        e.At = DateTime.Now;
        s.Log.Insert(0, e);
        if (s.Log.Count > LogSize) s.Log.RemoveRange(LogSize, s.Log.Count - LogSize);
    });

    // ---------- listening ----------

    /// <summary>Listens on one address: this PC's Tailscale address, or loopback in tests. Anything else is refused.</summary>
    public void Listen(IPAddress address, int port)
    {
        bool loopback = IPAddress.IsLoopback(address);
        if (!loopback && !Tailscale.InRange(address)) throw new InvalidOperationException("The link only listens on Tailscale.");
        StopListening();
        var s = new LinkHttpServer(address, from => loopback ? IPAddress.IsLoopback(from) : Tailscale.InRange(from), Handle);
        try { s.Start(port); }
        catch { s.Dispose(); throw; }
        _server = s;
    }

    public void StopListening()
    {
        _server?.Dispose();
        _server = null;
    }

    async Task<LinkResponse> Handle(LinkRequest r, CancellationToken ct)
    {
        if (r.Method == "POST" && r.Path == "/link/pair") return await AcceptPair(r, ct).ConfigureAwait(false);
        // Night Shift, which can't send our header, may use the models (nothing else) with a key made for that.
        bool models = r.Path.StartsWith("/link/ollama/", StringComparison.Ordinal);
        var peer = PeerFor(r.Header(KeyHeader)) ?? (models ? ModelsPeer(r.Header("Authorization")) : null) ?? throw new LinkHttpException(401, "This PC isn't paired with yours.");
        var from = r.From.ToString();
        if (peer.Address != from || peer.LastSeen is not { } seen || DateTime.UtcNow - seen > TimeSpan.FromMinutes(1))
            Update(_ => { peer.Address = from; peer.LastSeen = DateTime.UtcNow; });

        if (r.Method == "GET" && r.Path == "/link/hello") return LinkResponse.Json(await Hello().ConfigureAwait(false));
        if (r.Method == "GET" && r.Path.StartsWith("/link/data/", StringComparison.Ordinal)) return await SendData(r.Path["/link/data/".Length..], peer).ConfigureAwait(false);
        if (models) return await ForwardOllama(r, ct).ConfigureAwait(false);
        throw new LinkHttpException(404, "There's nothing at that address.");
    }

    /// <summary>The paired PC a key belongs to. Every stored key is compared, in constant time.</summary>
    LinkPeer? PeerFor(string? key)
    {
        if (key == null || !Key().IsMatch(key)) return null;
        var hash = Encoding.ASCII.GetBytes(Hash(key));
        LinkPeer? found = null;
        foreach (var p in Peers)
            if (CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(p.TheirKeyHash))) found = p;
        return found;
    }

    /// <summary>
    /// The key that only opens the other PC's models: worked out from the hash that PC stores, so it needs no
    /// setting up there and can't be turned back into the real key.
    /// </summary>
    static string ModelsKey(string keyHash) => Hash("orpheus-link-models:" + keyHash);

    LinkPeer? ModelsPeer(string? authorization)
    {
        if (authorization?.StartsWith("Bearer ", StringComparison.Ordinal) != true || authorization[7..] is not { } key || !Key().IsMatch(key)) return null;
        LinkPeer? found = null;
        foreach (var p in Peers)
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(key), Encoding.ASCII.GetBytes(ModelsKey(p.TheirKeyHash)))) found = p;
        return found;
    }

    /// <summary>What Night Shift needs to run local jobs on a paired PC, or null if the key can't be read.</summary>
    public (string Address, string Key)? ForNightShift(LinkPeer peer)
    {
        try
        {
            var (origin, key) = Target(peer);
            return (origin + "/link/ollama", ModelsKey(Hash(key)));
        }
        catch (HttpRequestException) { return null; }
    }

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    static string NewKey() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    static readonly byte[] Entropy = "Orpheus.Link"u8.ToArray();
    static string Protect(string s) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), Entropy, DataProtectionScope.CurrentUser));
    static string? Unprotect(string s)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }

    // ---------- pairing ----------

    /// <summary>A new 6-digit code, good for 10 minutes, 5 tries and one PC. Replaces any earlier code.</summary>
    public string NewCode()
    {
        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6");
        lock (_lock) _code = (Hash(code), Now() + CodeLife, 0);
        return code;
    }

    public void CancelCode() { lock (_lock) _code = null; }

    async Task<LinkResponse> AcceptPair(LinkRequest r, CancellationToken ct)
    {
        // Anyone on the tailnet can get this far, so a caller that never finishes sending mustn't hold a place.
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
        soon.CancelAfter(TimeSpan.FromSeconds(10));
        var m = JsonSerializer.Deserialize<PairMessage>(await r.ReadBody(4096, soon.Token).ConfigureAwait(false), LinkData.Json) ?? throw new InvalidDataException();
        lock (_lock)
        {
            if (_code is not { } c) throw new LinkHttpException(403, "No pairing code is active on that PC. Make one there first.");
            if (c.Expires < Now() || c.Tries >= CodeTries)
            {
                _code = null;
                throw new LinkHttpException(403, "That code has expired. Make a new one.");
            }
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash((m.Code ?? "").Trim())), Encoding.ASCII.GetBytes(c.Hash)))
            {
                int left = CodeTries - c.Tries - 1;
                _code = left > 0 ? c with { Tries = c.Tries + 1 } : null;
                throw new LinkHttpException(403, left > 0 ? $"Wrong code ({left} tries left)." : "Wrong code. Make a new one.");
            }
            if (!PcId().IsMatch(m.Id ?? "") || m.Id == State.PcId || !Key().IsMatch(m.Key ?? "") || m.Port is < 1 or > 65535)
                throw new LinkHttpException(400, "That request can't be read.");
            _code = null;
        }
        var ours = NewKey();
        var peer = AddPeer(m.Id!, m.Name, r.From.ToString(), m.Port, theyShow: ours, weShow: m.Key!);
        Paired?.Invoke(peer);
        return LinkResponse.Json(new PairMessage { Id = State.PcId, Name = State.PcName, Port = ListenPort, Key = ours });
    }

    LinkPeer AddPeer(string id, string? name, string address, int port, string theyShow, string weShow)
    {
        var peer = new LinkPeer
        {
            Id = id, Name = CleanName(name), Address = address, Port = port, TheirKeyHash = Hash(theyShow), OurKey = Protect(weShow),
            PairedAt = DateTime.UtcNow, LastSeen = DateTime.UtcNow,
        };
        Update(s => { s.Peers.RemoveAll(p => p.Id == id); s.Peers.Add(peer); });
        _offlineUntil.TryRemove(id, out _);
        return peer;
    }

    public static string CleanName(string? s)
    {
        s = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length == 0 ? "Other PC" : s.Length > 40 ? s[..40] : s;
    }

    /// <summary>Pairs with the PC showing <paramref name="code"/>. Throws with a readable reason.</summary>
    public async Task<LinkPeer> PairWith(string address, int port, string code, CancellationToken ct = default)
    {
        if (!Listening) throw new IOException("The link isn't listening yet. Check that Tailscale is connected on this PC.");
        var ip = await Resolve(address).ConfigureAwait(false);
        var theirs = NewKey(); // what the other PC will show us
        var body = JsonSerializer.Serialize(new PairMessage { Code = code.Trim(), Id = State.PcId, Name = State.PcName, Port = ListenPort, Key = theirs }, LinkData.Json);
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{ip}:{port}/link/pair") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(15));
        PairMessage reply;
        try
        {
            using var resp = await _http.SendAsync(req, cts.Token).ConfigureAwait(false);
            var text = await ReadText(resp, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new IOException(ErrorIn(text) ?? $"The other PC answered {(int)resp.StatusCode}.");
            reply = JsonSerializer.Deserialize<PairMessage>(text, LinkData.Json)!;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            throw new IOException("Couldn't reach that PC. Check that it's on, Tailscale is connected on both, and its link is switched on in Orpheus.", ex);
        }
        catch (JsonException ex) { throw new IOException("Something else answered at that address, not Orpheus.", ex); }
        if (reply == null || !PcId().IsMatch(reply.Id ?? "") || !Key().IsMatch(reply.Key ?? "")) throw new IOException("Something else answered at that address, not Orpheus.");
        return AddPeer(reply.Id!, reply.Name, ip.ToString(), port, theyShow: theirs, weShow: reply.Key!);
    }

    public void RemovePeer(string id) => Update(s =>
    {
        s.Peers.RemoveAll(p => p.Id == id);
        if (s.OllamaFrom == id) s.OllamaFrom = "";
    });

    /// <summary>Only Tailscale addresses (or loopback while listening there, in tests) are ever contacted.</summary>
    bool Allowed(IPAddress a) => _server is { } s && IPAddress.IsLoopback(s.Address) ? IPAddress.IsLoopback(a) : Tailscale.InRange(a);

    async Task<IPAddress> Resolve(string address)
    {
        address = address.Trim();
        if (!IPAddress.TryParse(address, out var ip))
        {
            try { ip = (await Dns.GetHostAddressesAsync(address, AddressFamily.InterNetwork).ConfigureAwait(false)).FirstOrDefault(Allowed); }
            catch (Exception ex) when (ex is SocketException or ArgumentException) { ip = null; }
        }
        return ip != null && Allowed(ip) ? ip : throw new IOException("That isn't a PC on your Tailscale network. Use its Tailscale address (it starts with 100.).");
    }

    // ---------- answering the other PC ----------

    async Task<HelloInfo> Hello()
    {
        var hello = new HelloInfo { Id = State.PcId, Name = State.PcName, OrpheusVersion = _version, Ollama = State.ShareOllama };
        foreach (var m in (await _modules().ConfigureAwait(false)).Where(m => Syncs(m.Id)))
        {
            CopyInfo info;
            try { info = m.Running ? Stored(m) : await WithGate(m.Id, () => Local(m)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; } // e.g. a link inside the folder: not offered
            info.Running = m.Running;
            hello.Modules.Add(info);
        }
        return hello;
    }

    async Task<LinkResponse> SendData(string id, LinkPeer peer)
    {
        var m = await FindModule(id).ConfigureAwait(false);
        if (m == null || !Syncs(id)) throw new LinkHttpException(404, "That module isn't shared on this PC.");
        var zip = Path.Combine(WorkDir(m), "send-" + Guid.NewGuid().ToString("N") + ".zip");
        SnapshotMeta snap;
        try
        {
            snap = await WithGate(id, async () =>
            {
                // Looked up again now that nothing else is touching the folder: it may have been opened meanwhile.
                if (await FindModule(id).ConfigureAwait(false) is not { Running: false } now) throw new LinkHttpException(409, "It's open on that PC.");
                var info = Local(now);
                if (info.Version == 0) throw new LinkHttpException(404, "There's no data for that module on that PC.");
                Directory.CreateDirectory(WorkDir(m));
                return LinkData.CreateSnapshot(FolderOf(now)!, id, LinkData.ReadMeta(FolderOf(now)!), zip, TempDir(m));
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LinkData.TryDelete(zip);
            if (ex is not (IOException or UnauthorizedAccessException)) throw;
            AddLog(new LinkLogEntry { Module = m.Name, What = "failed", Pc = peer.Name, Note = "Couldn't make a copy to send: " + ex.Message });
            throw new LinkHttpException(500, "That PC couldn't make a copy: " + ex.Message);
        }
        long size = new FileInfo(zip).Length;
        return new LinkResponse
        {
            ContentType = "application/zip",
            Length = size,
            Write = async (s, ct) =>
            {
                using var f = File.OpenRead(zip);
                await f.CopyToAsync(s, ct).ConfigureAwait(false);
            },
            Finished = ok =>
            {
                LinkData.TryDelete(zip);
                AddLog(new LinkLogEntry { Module = m.Name, What = ok ? "sent" : "failed", Pc = peer.Name, Bytes = size, ToVersion = snap.Version, Note = ok ? "" : "The connection dropped while sending." });
            },
        };
    }

    /// <summary>Passes a request to Ollama on this PC. Only chat, embeddings and reading the model list: nothing that adds, removes or changes models.</summary>
    async Task<LinkResponse> ForwardOllama(LinkRequest r, CancellationToken ct)
    {
        if (!State.ShareOllama) throw new LinkHttpException(403, "That PC isn't sharing its models.");
        var path = r.Path["/link/ollama".Length..];
        bool post = r.Method == "POST" && OllamaPost.Contains(path);
        if (!post && !(r.Method == "GET" && OllamaGet.Contains(path))) throw new LinkHttpException(403, "The link only shares using models, not managing them. Do that on the other PC.");
        var req = new HttpRequestMessage(post ? HttpMethod.Post : HttpMethod.Get, new Uri(OllamaBase, path));
        if (post)
        {
            req.Content = new ByteArrayContent(await r.ReadBody(64 * 1024 * 1024, ct).ConfigureAwait(false));
            req.Content.Headers.ContentType = new("application/json");
        }
        HttpResponseMessage resp;
        try { resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false); }
        catch (HttpRequestException) { req.Dispose(); throw new LinkHttpException(502, "Ollama isn't running on that PC."); }
        return new LinkResponse
        {
            Status = (int)resp.StatusCode,
            ContentType = resp.Content.Headers.ContentType?.MediaType == "application/x-ndjson" ? "application/x-ndjson" : "application/json",
            Write = async (s, c) =>
            {
                await using var body = await resp.Content.ReadAsStreamAsync(c).ConfigureAwait(false);
                await body.CopyToAsync(s, c).ConfigureAwait(false);
            },
            Finished = _ => { resp.Dispose(); req.Dispose(); },
        };
    }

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

    // ---------- comparing ----------

    /// <summary>
    /// Compares two copies. The base is the version at which they last matched, which either side may have recorded.
    /// A side whose version isn't the base has changed since.
    /// </summary>
    public static LinkCompare Compare(CopyInfo ours, string ourId, CopyInfo theirs, string theirId)
    {
        bool a = ours.SyncedFrom.TryGetValue(theirId, out var x), b = theirs.SyncedFrom.TryGetValue(ourId, out var y);
        if (theirs.Version == 0) return ours.Version == 0 ? LinkCompare.Same : a || b ? LinkCompare.OursNewer : LinkCompare.FirstSync;
        if (ours.Version > 0 && ours.Hash == theirs.Hash) return LinkCompare.Same;
        if (!a && !b) return LinkCompare.FirstSync;
        if (ours.Version == 0) return LinkCompare.TheirsNewer; // nothing here to lose
        long @base = Math.Max(a ? x : 0, b ? y : 0);
        bool weChanged = ours.Version != @base, theyChanged = theirs.Version != @base;
        return weChanged && theyChanged ? LinkCompare.Conflict : theyChanged ? LinkCompare.TheirsNewer : weChanged ? LinkCompare.OursNewer : LinkCompare.Same;
    }

    /// <summary>
    /// A suggestion for the first sync, or Later when it isn't clear. The newer copy normally wins, but not when it's
    /// much smaller: that's often a fresh, nearly empty database made by just opening the module once.
    /// </summary>
    public static LinkChoice Suggest(CopyInfo ours, CopyInfo theirs)
    {
        if (theirs.Version == 0) return LinkChoice.KeepOurs;
        if (ours.Version == 0) return LinkChoice.TakeTheirs;
        bool weAreNewer = ours.Modified >= theirs.Modified;
        var (newer, older) = weAreNewer ? (ours, theirs) : (theirs, ours);
        return newer.Bytes * 2 < older.Bytes ? LinkChoice.Later : weAreNewer ? LinkChoice.KeepOurs : LinkChoice.TakeTheirs;
    }

    // ---------- syncing ----------

    sealed class UnpairedException() : IOException("This PC isn't paired there any more. Pair the two again.");

    /// <summary>Asks a paired PC what it has. Null if it can't be reached (remembered briefly, so opening modules stays quick).</summary>
    public async Task<HelloInfo?> SayHello(LinkPeer peer, bool force = false, CancellationToken ct = default)
    {
        if (!force && _offlineUntil.TryGetValue(peer.Id, out var until) && DateTime.UtcNow < until) return null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            using var resp = await Get(peer, "/link/hello", cts.Token).ConfigureAwait(false);
            _offlineUntil.TryRemove(peer.Id, out _);
            if (resp.StatusCode == HttpStatusCode.Unauthorized) throw new UnpairedException();
            if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"It answered {(int)resp.StatusCode}.");
            var hello = JsonSerializer.Deserialize<HelloInfo>(await ReadText(resp, cts.Token).ConfigureAwait(false), LinkData.Json);
            if (hello?.Modules == null || hello.Id != peer.Id) return null;
            hello.Modules.RemoveAll(m => m == null || m.SyncedFrom == null || m.Hash == null || m.Id == null || m.Version < 0);
            if (peer.Name != CleanName(hello.Name) || peer.LastSeen is not { } seen || DateTime.UtcNow - seen > TimeSpan.FromMinutes(1))
                Update(_ => { peer.Name = CleanName(hello.Name); peer.LastSeen = DateTime.UtcNow; });
            return hello;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (UnpairedException) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException)
        {
            _offlineUntil[peer.Id] = DateTime.UtcNow.AddSeconds(20);
            return null;
        }
    }

    Task<HttpResponseMessage> Get(LinkPeer peer, string path, CancellationToken ct)
    {
        var req = Request(peer, HttpMethod.Get, path);
        return _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    /// <summary>A request to a paired PC with our key on it.</summary>
    HttpRequestMessage Request(LinkPeer peer, HttpMethod method, string path)
    {
        var (origin, key) = Target(peer);
        var req = new HttpRequestMessage(method, origin + path);
        req.Headers.Add(KeyHeader, key);
        return req;
    }

    (string Origin, string Key) Target(LinkPeer peer)
    {
        if (!IPAddress.TryParse(peer.Address, out var ip) || !Allowed(ip)) throw new HttpRequestException("The other PC isn't on Tailscale.");
        return ($"http://{ip}:{peer.Port}", Unprotect(peer.OurKey) ?? throw new HttpRequestException("The key for that PC can't be read. Pair again."));
    }

    /// <summary>Where the Local AI page should go to use a paired PC's models, or null for this PC's own.</summary>
    public (string Base, string Key)? RemoteOllama()
    {
        LinkPeer? p;
        lock (_lock) p = State.Enabled && State.OllamaFrom.Length > 0 ? State.Peers.FirstOrDefault(x => x.Id == State.OllamaFrom) : null;
        if (p == null) return null;
        var (origin, key) = Target(p);
        return (origin + "/link/ollama", key);
    }

    static async Task<string> ReadText(HttpResponseMessage resp, CancellationToken ct)
    {
        await using var s = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        int n;
        while ((n = await s.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > 4 * 1024 * 1024) throw new IOException("The answer is too large.");
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    static string? ErrorIn(string body)
    {
        try
        {
            using var d = JsonDocument.Parse(body);
            return d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("error", out var e) ? CleanText(e.ToString()) : null;
        }
        catch (JsonException) { return null; }
    }

    static string CleanText(string s) => new string(s.Where(c => !char.IsControl(c)).Take(300).ToArray());

    /// <summary>
    /// Called as a module starts, before its program runs. Takes the other PC's copy if only that one changed;
    /// asks (when someone's there to answer) if both did. Whatever goes wrong, this PC's copy is left as it was.
    /// Throws only if the data folder itself couldn't be put back.
    /// </summary>
    public Task<LinkOutcome> BeforeStart(LinkModule m, Func<LinkOutcome, Task<LinkChoice>>? ask, CancellationToken ct)
    {
        var peers = Peers;
        if (!Syncs(m.Id)) return Task.FromResult(new LinkOutcome(LinkOutcomeKind.Off));
        return WithGate(m.Id, async () =>
        {
            LinkData.Recover(m.Project, Parking(m));
            var result = new LinkOutcome(LinkOutcomeKind.UpToDate);
            foreach (var peer in peers)
            {
                LinkOutcome one;
                try { one = await SyncWith(peer, m, ask, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or InvalidDataException)
                {
                    LinkData.Recover(m.Project, Parking(m));
                    one = Fail(m, peer, ex.Message);
                }
                // With several PCs, report the one most worth knowing about.
                if (one.Kind > result.Kind) result = one;
            }
            return result;
        });
    }

    LinkOutcome Fail(LinkModule m, LinkPeer peer, string why)
    {
        AddLog(new LinkLogEntry { Module = m.Name, What = "failed", Pc = peer.Name, Note = why });
        return new LinkOutcome(LinkOutcomeKind.Failed, peer, why);
    }

    async Task<LinkOutcome> SyncWith(LinkPeer peer, LinkModule m, Func<LinkOutcome, Task<LinkChoice>>? ask, CancellationToken ct)
    {
        if (await SayHello(peer, ct: ct).ConfigureAwait(false) is not { } hello) return new LinkOutcome(LinkOutcomeKind.Offline, peer);
        if (hello.Modules.FirstOrDefault(x => x.Id == m.Id) is not { } theirs) return new LinkOutcome(LinkOutcomeKind.UpToDate, peer);
        var ours = Local(m);
        var compare = Compare(ours, State.PcId, theirs, peer.Id);
        if (theirs.Running) return new LinkOutcome(LinkOutcomeKind.OpenThere, peer) { Ours = ours, Theirs = theirs, Compare = compare };
        switch (compare)
        {
            case LinkCompare.TheirsNewer:
                await Take(peer, m, ours, theirs, ct).ConfigureAwait(false);
                return new LinkOutcome(LinkOutcomeKind.Received, peer);
            case LinkCompare.Conflict or LinkCompare.FirstSync:
                var need = new LinkOutcome(LinkOutcomeKind.NeedsChoice, peer) { Ours = ours, Theirs = theirs, Compare = compare };
                var choice = ask == null ? LinkChoice.Later : await ask(need).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                if (choice == LinkChoice.Later) return need;
                return await Apply(peer, m, ours, theirs, choice, ct).ConfigureAwait(false);
            case LinkCompare.Same:
                NoteSame(peer, m, ours, theirs);
                break;
        }
        return new LinkOutcome(LinkOutcomeKind.UpToDate, peer);
    }

    /// <summary>Records that two copies match, so the next change on either side is recognised as the newer one.</summary>
    static void NoteSame(LinkPeer peer, LinkModule m, CopyInfo ours, CopyInfo theirs)
    {
        if (ours.Version == 0 || theirs.Version < ours.Version || FolderOf(m) is not { } folder) return;
        var meta = LinkData.ReadMeta(folder);
        if (meta.Version == theirs.Version && meta.SyncedFrom.GetValueOrDefault(peer.Id) == theirs.Version) return;
        meta.Version = theirs.Version;
        meta.SyncedFrom[peer.Id] = theirs.Version;
        LinkData.WriteMeta(folder, meta);
    }

    async Task<LinkOutcome> Apply(LinkPeer peer, LinkModule m, CopyInfo ours, CopyInfo theirs, LinkChoice choice, CancellationToken ct)
    {
        if (choice == LinkChoice.TakeTheirs)
        {
            if (theirs.Version == 0) throw new IOException($"{peer.Name} has no data for {m.Name}.");
            await Take(peer, m, ours, theirs, ct).ConfigureAwait(false);
            return new LinkOutcome(LinkOutcomeKind.Received, peer);
        }
        if (ours.Version == 0 || FolderOf(m) is not { } folder) throw new IOException($"This PC has no data for {m.Name} to keep.");
        // The copy that loses is kept too: a download of it here, and the other PC backs its own up before replacing it.
        var note = "";
        LinkData.Backup(folder, BackupDir(m.Id), ours.Version);
        if (theirs.Version > 0)
        {
            var zip = Path.Combine(WorkDir(m), "other.zip");
            try
            {
                await Download(peer, m, theirs, zip, ct).ConfigureAwait(false);
                LinkData.AddToBackups(zip, BackupDir(m.Id), theirs.Version, peer.Name);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException) { note = $"{peer.Name}'s copy couldn't be fetched for the backups here ({ex.Message}); it's backed up there when it's replaced."; }
            finally { LinkData.TryDelete(zip); }
        }
        var meta = LinkData.ReadMeta(folder);
        meta.Version = Math.Max(ours.Version, theirs.Version) + 1; // newer than both, so the other PC takes it
        meta.SyncedFrom[peer.Id] = theirs.Version;
        LinkData.WriteMeta(folder, meta);
        AddLog(new LinkLogEntry { Module = m.Name, What = "kept", Pc = peer.Name, Bytes = ours.Bytes, FromVersion = ours.Version, ToVersion = meta.Version, Note = note });
        return new LinkOutcome(LinkOutcomeKind.UpToDate, peer);
    }

    /// <summary>Fetch, check, back up, swap. Until the swap (a rename) nothing on this PC has changed.</summary>
    async Task Take(LinkPeer peer, LinkModule m, CopyInfo ours, CopyInfo theirs, CancellationToken ct)
    {
        var work = WorkDir(m);
        var zip = Path.Combine(work, "received.zip");
        var staged = Path.Combine(work, "new");
        try
        {
            LinkData.DeleteFolder(staged);
            Directory.CreateDirectory(staged);
            long size = await Download(peer, m, theirs, zip, ct).ConfigureAwait(false);
            var snap = LinkData.ExtractVerified(zip, staged, m.Id);
            if (snap.Version < theirs.Version) throw new InvalidDataException("The other PC sent an older copy than it offered.");
            var folder = FolderOf(m) ?? Path.Combine(m.Project, snap.Folder);
            var synced = snap.SyncedFrom.Where(x => x.Key != State.PcId).ToDictionary();
            synced[peer.Id] = snap.Version;
            LinkData.WriteMeta(staged, new LinkMeta { Version = snap.Version, LastPc = CleanName(snap.LastPc), Hash = snap.Hash, SyncedFrom = synced });
            ct.ThrowIfCancellationRequested();
            LinkData.CheckNotInUse(FolderOf(m));
            // Backed up only once there's a good copy to replace it with, so failed tries don't push out older backups.
            LinkData.Backup(FolderOf(m), BackupDir(m.Id), ours.Version);
            LinkData.Swap(folder, staged, Path.Combine(Parking(m), Path.GetFileName(folder)));
            _measured.TryRemove(m.Id, out _);
            AddLog(new LinkLogEntry { Module = m.Name, What = "received", Pc = peer.Name, Bytes = size, FromVersion = ours.Version, ToVersion = snap.Version });
        }
        finally
        {
            LinkData.TryDelete(zip);
            LinkData.DeleteFolder(staged);
        }
    }

    async Task<long> Download(LinkPeer peer, LinkModule m, CopyInfo theirs, string zip, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
        // Making the copy can take a while on the other side; after that, 30 s of silence means it's gone.
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMinutes(5));
        try
        {
            using var resp = await Get(peer, "/link/data/" + m.Id, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new IOException(ErrorIn(await ReadText(resp, cts.Token).ConfigureAwait(false)) ?? $"{peer.Name} answered {(int)resp.StatusCode}.");
            long size = resp.Content.Headers.ContentLength ?? throw new IOException($"{peer.Name} didn't say how big the copy is.");
            LinkData.CheckSpace(zip, size);
            await using var src = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            await using var dst = File.Create(zip);
            var buf = new byte[1 << 16];
            long total = 0;
            int n;
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            while ((n = await src.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), cts.Token).ConfigureAwait(false);
                total += n;
                cts.CancelAfter(TimeSpan.FromSeconds(30));
            }
            if (total != size) throw new IOException("The connection dropped part-way.");
            return total;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException($"{peer.Name} stopped answering."); }
    }

    /// <summary>Both sides of every module that syncs with a PC, for the first-sync review. Modules only added on one PC are named separately.</summary>
    public async Task<(List<(LinkModule Module, CopyInfo Ours, CopyInfo Theirs, LinkCompare Compare)> Both, List<string> OnlyThere)> Review(LinkPeer peer, CancellationToken ct = default)
    {
        var hello = await SayHello(peer, force: true, ct).ConfigureAwait(false) ?? throw new IOException($"{peer.Name} can't be reached. Orpheus must be open there, with Tailscale connected on both PCs.");
        var rows = new List<(LinkModule, CopyInfo, CopyInfo, LinkCompare)>();
        var mine = (await _modules().ConfigureAwait(false)).Where(m => Syncs(m.Id)).ToList();
        foreach (var m in mine)
        {
            if (hello.Modules.FirstOrDefault(x => x.Id == m.Id) is not { } theirs) continue;
            CopyInfo ours;
            try { ours = m.Running ? Stored(m) : await WithGate(m.Id, () => Local(m)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            rows.Add((m, ours, theirs, Compare(ours, State.PcId, theirs, peer.Id)));
        }
        var known = (await _modules().ConfigureAwait(false)).Select(m => m.Id).ToHashSet();
        return (rows, hello.Modules.Where(x => x.Version > 0 && !known.Contains(x.Id)).Select(x => CleanName(x.Name)).ToList());
    }

    /// <summary>Carries out the owner's choice for a stopped module.</summary>
    public Task<LinkOutcome> Resolve(LinkPeer peer, string moduleId, LinkChoice choice, CancellationToken ct = default) => WithGate(moduleId, async () =>
    {
        var m = await FindModule(moduleId).ConfigureAwait(false) ?? throw new IOException("That module isn't in Orpheus any more.");
        try
        {
            if (m.Running) throw new IOException($"Stop {m.Name} first.");
            var hello = await SayHello(peer, force: true, ct).ConfigureAwait(false) ?? throw new IOException($"{peer.Name} can't be reached.");
            var theirs = hello.Modules.FirstOrDefault(x => x.Id == moduleId) ?? throw new IOException($"{peer.Name} isn't sharing {m.Name}.");
            if (theirs.Running) throw new IOException($"{m.Name} is open on {peer.Name}. Close it there first.");
            return await Apply(peer, m, Local(m), theirs, choice, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or InvalidDataException)
        {
            LinkData.Recover(m.Project, Parking(m));
            return Fail(m, peer, ex.Message);
        }
    });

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
