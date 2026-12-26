using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Orpheus.Link;

/// <summary>
/// Telling the other PC that a module's data changed, so it fetches it straight away and this PC can then be shut.
/// The message carries no data and writes nothing: the PC that gets it fetches, exactly as it would on opening the module.
/// </summary>
public sealed partial class LinkNode
{
    /// <summary>The other PC's answer to "this changed".</summary>
    sealed class ChangedReply
    {
        /// <summary>received, same, choose, off, failed or later.</summary>
        public string Result { get; set; } = "";
    }

    const string ChangedPath = "/link/changed/";

    /// <summary>The version each PC last heard about. In memory only, so every start of Orpheus says it once more.</summary>
    readonly ConcurrentDictionary<(string Module, string Peer), long> _announced = new();
    /// <summary>Messages that didn't get through (or came at a bad moment there), to send again.</summary>
    readonly ConcurrentDictionary<(string Module, string Peer), bool> _unannounced = new();

    /// <summary>One message at a time to each PC, so a start with many modules doesn't fill its few connections.</summary>
    readonly ConcurrentDictionary<string, SemaphoreSlim> _lines = new();

    /// <summary>Another PC's message made this one look: the module, and what came of it.</summary>
    public event Action<LinkModule, LinkOutcome>? Prefetched;

    /// <summary>
    /// After a module stops: gives its data a new version if it changed, then tells each paired PC that hasn't heard of
    /// this version. Returns once they have fetched it (or couldn't), so the caller knows when it's safe to close.
    /// </summary>
    public async Task StoppedAndTell(string moduleId, CancellationToken ct = default)
    {
        await NoteStopped(moduleId).ConfigureAwait(false);
        await Task.WhenAll(Peers.Select(p => Tell(p, moduleId, ct))).ConfigureAwait(false);
    }

    /// <summary>Tries again with the messages that didn't get through.</summary>
    public Task TellAgain(CancellationToken ct = default)
    {
        var peers = Peers;
        return Task.WhenAll(_unannounced.Keys.ToList().Select(k =>
        {
            if (peers.FirstOrDefault(p => p.Id == k.Peer) is { } peer) return Tell(peer, k.Module, ct);
            _unannounced.TryRemove(k, out _);
            return Task.CompletedTask;
        }));
    }

    async Task Tell(LinkPeer peer, string moduleId, CancellationToken ct)
    {
        var line = _lines.GetOrAdd(peer.Id, _ => new SemaphoreSlim(1));
        await line.WaitAsync(ct).ConfigureAwait(false);
        try { await TellNow(peer, moduleId, ct).ConfigureAwait(false); }
        finally { line.Release(); }
    }

    async Task TellNow(LinkPeer peer, string moduleId, CancellationToken ct)
    {
        var key = (moduleId, peer.Id);
        // Running again: it isn't finished changing, and stopping will bring us back here.
        if (!Syncs(moduleId) || await FindModule(moduleId).ConfigureAwait(false) is not { Running: false } m)
        {
            _unannounced.TryRemove(key, out _);
            return;
        }
        long version;
        try { version = Stored(m).Version; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        if (version == 0 || (_announced.TryGetValue(key, out var last) && last == version))
        {
            _unannounced.TryRemove(key, out _);
            return;
        }
        // Set before sending, so it's still there to retry if this is cut short.
        _unannounced[key] = true;
        if (!Listening) return; // Tailscale isn't up yet
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMinutes(6)); // it answers once it has fetched the copy
            using var req = Request(peer, HttpMethod.Post, ChangedPath + moduleId);
            req.Content = new ByteArrayContent([]);
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
            // A refusal (an older Orpheus, or no longer paired) won't change by asking again.
            if (resp.IsSuccessStatusCode &&
                JsonSerializer.Deserialize<ChangedReply>(await ReadText(resp, cts.Token).ConfigureAwait(false), LinkData.Json)?.Result == "later") return;
            _announced[key] = version;
            _unannounced.TryRemove(key, out _);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or JsonException) { } // kept in _unannounced
    }

    /// <summary>A paired PC says a module's data changed there.</summary>
    async Task<LinkResponse> HeardChanged(string moduleId, LinkPeer peer, CancellationToken ct)
    {
        static LinkResponse Say(string result) => LinkResponse.Json(new ChangedReply { Result = result });
        if (await FindModule(moduleId).ConfigureAwait(false) is not { } m || !Syncs(moduleId)) return Say("off");
        _offlineUntil.TryRemove(peer.Id, out _); // it just called
        var outcome = await Prefetch(peer, m, ct).ConfigureAwait(false);
        if (outcome == null) return Say("later");
        Prefetched?.Invoke(m, outcome);
        return Say(outcome.Kind switch
        {
            LinkOutcomeKind.Received => "received",
            LinkOutcomeKind.NeedsChoice => "choose",
            LinkOutcomeKind.Failed => "failed",
            LinkOutcomeKind.Offline or LinkOutcomeKind.OpenThere => "later",
            _ => "same",
        });
    }

    /// <summary>
    /// Takes that PC's copy if only it changed, with the same checks, backup and swap as opening the module. With nobody
    /// to ask, a conflict or first sync is left alone. Null if the module is running here.
    /// </summary>
    Task<LinkOutcome?> Prefetch(LinkPeer peer, LinkModule module, CancellationToken ct) => WithGateAsking(module.Id, async () =>
    {
        // Looked up now that nothing else is touching the folder: it may have been opened meanwhile. One opened from
        // here on waits for this to finish before its program starts.
        if (await FindModule(module.Id).ConfigureAwait(false) is not { Running: false } m) return null;
        LinkData.Recover(m.Project, Parking(m));
        return (LinkOutcome?)await TrySync(peer, m, null, ct).ConfigureAwait(false);
    });
}
