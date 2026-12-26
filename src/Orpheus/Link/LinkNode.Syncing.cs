using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Orpheus.Link;

/// <summary>The asking side: comparing copies with the other PC and taking or sending the newer one.</summary>
public sealed partial class LinkNode
{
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
        return WithGateAsking(m.Id, async () =>
        {
            LinkData.Recover(m.Project, Parking(m));
            var result = new LinkOutcome(LinkOutcomeKind.UpToDate);
            foreach (var peer in peers)
            {
                var one = await TrySync(peer, m, ask, ct).ConfigureAwait(false);
                // With several PCs, report the one most worth knowing about.
                if (one.Kind > result.Kind) result = one;
            }
            return result;
        });
    }

    /// <summary><see cref="SyncWith"/>, with a failure logged and this PC's folder put back.</summary>
    async Task<LinkOutcome> TrySync(LinkPeer peer, LinkModule m, Func<LinkOutcome, Task<LinkChoice>>? ask, CancellationToken ct)
    {
        try { return await SyncWith(peer, m, ask, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException or InvalidDataException)
        {
            LinkData.Recover(m.Project, Parking(m));
            return Fail(m, peer, ex.Message);
        }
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
    public Task<LinkOutcome> Resolve(LinkPeer peer, string moduleId, LinkChoice choice, CancellationToken ct = default) => WithGateAsking(moduleId, async () =>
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
}
