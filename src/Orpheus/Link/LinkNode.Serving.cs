using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Orpheus.Link;

/// <summary>The listening side: pairing, and answering the other PC.</summary>
public sealed partial class LinkNode
{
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
        if (r.Method == "GET" && r.Path == "/link/nightshift/jobs") return await SendJobs().ConfigureAwait(false);
        // Only ever makes this PC fetch: nothing in the message is written here.
        if (r.Method == "POST" && r.Path.StartsWith(ChangedPath, StringComparison.Ordinal)) return await HeardChanged(r.Path[ChangedPath.Length..], peer, ct).ConfigureAwait(false);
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
            try { info = m.Running ? Stored(m) : await LocalOrStored(m).ConfigureAwait(false); }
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
}
