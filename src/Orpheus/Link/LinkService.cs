using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Orpheus.Models;
using Orpheus.Modules;
using Orpheus.Services;

namespace Orpheus.Link;

/// <summary>
/// Joins <see cref="LinkNode"/> to Orpheus: listens on this PC's Tailscale address while the link is on, syncs a
/// module's data as it starts, and keeps a status per module for its title bar and Settings → Devices.
/// </summary>
public static class LinkService
{
    static LinkNode? _node;
    static DispatcherTimer? _timer, _jobsTimer;
    static readonly ConcurrentDictionary<string, LinkOutcome> Statuses = new();

    /// <summary>Captures use sample data and never open a port.</summary>
    public static bool Offline { get; set; }

    public static LinkNode Node => _node ??= new LinkNode(ConfigService.LocalDataDir, Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "", Modules);

    public static bool Active => _node is { State.Enabled: true };

    /// <summary>Why the link isn't reachable although it's on, or null.</summary>
    public static string? Problem { get; private set; }

    /// <summary>A module's status changed (its id). Raised on the UI thread.</summary>
    public static event Action<string>? StatusChanged;

    static Dispatcher? Ui => Application.Current?.Dispatcher;

    /// <summary>Called once when the main window opens, before any module starts.</summary>
    public static void Start()
    {
        if (_timer != null) return;
        Node.Paired += p => Ui?.BeginInvoke(() => NotificationCenter.Post($"Paired with {p.Name}",
            "It can now fetch your modules' data over Tailscale. If this wasn't you, remove it in Settings → Devices."));
        // Tailscale can connect after Orpheus starts, or drop: follow its address.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _timer.Tick += (_, _) => RefreshListener();
        _timer.Start();
        Node.Prefetched += (m, o) => Ui?.BeginInvoke(() => OnPrefetched(m.Id, o));
        Node.OwnJobs = NightShiftJobs;
        Node.HoldJob = HoldNightShiftJob;
        Node.JobClashed += (job, peer, clash, held) => Ui?.BeginInvoke(() => PostClash(job, peer, clash, held));
        Node.JobsChanged += () => Ui?.BeginInvoke(() => JobsChanged?.Invoke());
        _jobsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        _jobsTimer.Tick += (_, _) => { _ = SyncJobs(); TellAgain(); };
        _jobsTimer.Start();
        NetworkChange.NetworkAddressChanged += (_, _) => Ui?.BeginInvoke(RefreshListener);
        RefreshListener();
        // Notice changes made since last time now, so the other PC's first question is answered quickly.
        if (Active && Node.Peers.Count > 0)
            foreach (var e in ConfigService.Current.Modules.ToList()) ModuleStopped(e.Id);
        _ = SyncJobs();
    }

    // ---------- Night Shift's jobs ----------

    /// <summary>The other PCs' Night Shift jobs were refreshed. Raised on the UI thread.</summary>
    public static event Action? JobsChanged;

    static bool _syncingJobs;

    /// <summary>Refreshes the other PCs' jobs now (it also happens every minute). Call on the UI thread.</summary>
    public static async Task SyncJobs()
    {
        if (_syncingJobs || Offline || !Active) return;
        _syncingJobs = true;
        try { await Task.Run(() => Node.SyncJobs()); }
        catch (OperationCanceledException) { }
        finally { _syncingJobs = false; }
    }

    static async Task<ModuleHost?> RunningNightShift() =>
        Ui is { } ui && await ui.InvokeAsync(() => ModuleManager.Find("nightshift")) is { State: ModuleState.Running } h ? h : null;

    /// <summary>From the module while it's running, else from nightshift.exe, which reads the same queue.</summary>
    static async Task<List<LinkJob>?> NightShiftJobs()
    {
        if (Offline) return null;
        JsonArray? jobs = null;
        try
        {
            if (await RunningNightShift() is { } h) jobs = JsonNode.Parse(await Widgets.ModuleApi.GetAsync(h, "/api/jobs")) as JsonArray;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException) { }
        jobs ??= (await LocalAi.NightShiftCli.List()).Jobs;
        return jobs == null ? null : LinkJobs.Read(jobs, DateTimeOffset.UtcNow);
    }

    /// <summary>Moves a waiting job to Ideas through Night Shift's own API, then checks that it's there.</summary>
    static async Task<bool> HoldNightShiftJob(long id)
    {
        try
        {
            if (Offline || await RunningNightShift() is not { } h) return false;
            await Widgets.ModuleApi.SendAsync(h, System.Net.Http.HttpMethod.Put, $"/api/jobs/{id}", new JsonObject { ["status"] = "idea" });
            return JsonNode.Parse(await Widgets.ModuleApi.GetAsync(h, "/api/jobs")) is JsonArray jobs
                && jobs.Any(j => (long?)j?["id"] == id && (string?)j?["status"] == "idea");
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException) { return false; }
    }

    static void PostClash(LinkJob job, LinkPeer peer, JobClash clash, bool held)
    {
        if (clash == JobClash.RunningOnBoth)
        {
            NotificationCenter.Post($"Running on both PCs: {job.Title}", $"#{job.Id} here is also running on {peer.Name}. Stop one of them in Night Shift.", moduleId: "nightshift");
            return;
        }
        var why = clash switch
        {
            JobClash.StartedThere => $"{peer.Name} has already started it",
            JobClash.DoneThere => $"{peer.Name} has already done it",
            _ => $"it's in {peer.Name}'s queue too",
        };
        NotificationCenter.Post(held ? $"Left to {peer.Name}: {job.Title}" : $"On both PCs: {job.Title}",
            held ? $"#{job.Id} was moved to Ideas here because {why}. To run it here anyway, queue it again; it won't be moved twice."
                 : $"#{job.Id} may be done twice: {why}. Open Night Shift in Orpheus so the link can hold it, or remove one.", moduleId: "nightshift");
    }

    public static void SetEnabled(bool on)
    {
        Node.Update(s => s.Enabled = on);
        if (!on) { Node.CancelCode(); Statuses.Clear(); }
        RefreshListener();
    }

    static void RefreshListener()
    {
        if (Offline) return;
        var before = (Problem, Node.ListenAddress);
        if (!Active) { Node.StopListening(); Problem = null; }
        else if (Tailscale.LocalAddress() is not { } ip)
        {
            Node.StopListening();
            Problem = Tailscale.Installed ? "Tailscale isn't connected on this PC. Open it and sign in." : "Tailscale isn't installed on this PC. Get it from tailscale.com and sign in.";
        }
        else if (!ip.Equals(Node.ListenAddress))
        {
            try { Node.Listen(ip, Node.State.Port); Problem = null; }
            catch (SocketException ex) { Problem = $"Couldn't listen on {ip}:{Node.State.Port} ({ex.Message})"; }
        }
        if (before != (Problem, Node.ListenAddress)) ListenerChanged?.Invoke();
    }

    /// <summary>The link started or stopped listening. Raised on the UI thread.</summary>
    public static event Action? ListenerChanged;

    static async Task<IReadOnlyList<LinkModule>> Modules()
    {
        if (Ui is not { } ui) return [];
        var entries = await ui.InvokeAsync(() => ConfigService.Current.Modules
            .Select(e => (e.Id, e.Name, e.Folder, Running: ModuleManager.Get(e).State is ModuleState.Starting or ModuleState.Running)).ToList());
        return entries.Select(e => new LinkModule(e.Id, e.Name, Project(e.Folder), e.Running)).ToList();
    }

    static string Project(string folder)
    {
        try { return ModuleManifest.Load(folder).ProjectFolder; }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return folder; }
    }

    // ---------- modules starting and stopping ----------

    /// <summary>
    /// Brings a module's data up to date before its program runs. Never throws for a sync problem (the module then
    /// starts with what's here); throws IOException only if its data folder is missing after a failed swap.
    /// </summary>
    public static async Task BeforeStart(ModuleHost host, Action<string> log, CancellationToken ct)
    {
        if (!Active || Node.Peers.Count == 0) return;
        var e = host.Entry;
        var project = await Task.Run(() => Project(e.Folder), ct);
        // Only ask when you've just opened the module's page; one started in the background uses what's here.
        Func<LinkOutcome, Task<LinkChoice>>? ask = ModuleManager.IsShowing(host) && Application.Current?.MainWindow is { IsVisible: true, WindowState: not WindowState.Minimized } w
            ? o => w.Dispatcher.InvokeAsync(() => ct.IsCancellationRequested ? LinkChoice.Later : Views.Dialogs.LinkDialogs.Choose(w, e.Name, o)).Task
            : null;
        var outcome = await Node.BeforeStart(new LinkModule(e.Id, e.Name, project, true), ask, ct);
        log("Link: " + Describe(outcome).Text + (outcome.Detail.Length > 0 ? $" ({outcome.Detail})" : ""));
        SetStatus(e.Id, outcome);
        if (outcome.Kind == LinkOutcomeKind.NeedsChoice)
            NotificationCenter.Post(outcome.Compare == LinkCompare.FirstSync ? $"{e.Name}: choose which PC's data to use" : $"{e.Name} changed on both PCs",
                $"This PC and {outcome.Peer!.Name} have different data. {e.Name} is using this PC's, and nothing was overwritten. Choose from {e.Name}'s title bar or Settings → Devices.", moduleId: e.Id);
        else if (outcome.Kind == LinkOutcomeKind.Failed)
            NotificationCenter.Post($"{e.Name} wasn't synced", outcome.Detail + $"\nIt's using this PC's copy, which wasn't changed.", moduleId: e.Id);
    }

    /// <summary>Gives the module's data its new version, and has the other PC fetch it while this one is still on.</summary>
    public static void ModuleStopped(string id)
    {
        if (!Active || Node.Peers.Count == 0) return;
        var work = Task.Run(async () =>
        {
            try { await Node.StoppedAndTell(id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TaskCanceledException) { } // looked at again when it's next needed
        });
        lock (Sending)
        {
            Sending.RemoveAll(t => t.IsCompleted);
            Sending.Add(work);
        }
    }

    static readonly List<Task> Sending = new();

    /// <summary>Finishes when the changes from stopped modules have been fetched by the other PC, or can't be.</summary>
    public static Task Sent()
    {
        lock (Sending) return Task.WhenAll(Sending.ToList());
    }

    static bool _telling;

    /// <summary>The other PC was asleep or had the module open: say it again. Call on the UI thread.</summary>
    static async void TellAgain()
    {
        if (_telling || Offline || !Active) return;
        _telling = true;
        try { await Task.Run(() => Node.TellAgain()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TaskCanceledException) { }
        finally { _telling = false; }
    }

    /// <summary>The other PC's change was looked at in the background: show it in the module's title bar.</summary>
    static void OnPrefetched(string id, LinkOutcome o)
    {
        // "Up to date" only replaces a choice that no longer needs making.
        if (o.Kind is LinkOutcomeKind.Received or LinkOutcomeKind.NeedsChoice or LinkOutcomeKind.Failed
            || (o.Kind == LinkOutcomeKind.UpToDate && Status(id)?.Kind == LinkOutcomeKind.NeedsChoice))
            SetStatus(id, o);
    }

    static void SetStatus(string id, LinkOutcome o)
    {
        Statuses[id] = o;
        if (Ui is { } ui) ui.BeginInvoke(() => StatusChanged?.Invoke(id));
    }

    public static LinkOutcome? Status(string id) => Active ? Statuses.GetValueOrDefault(id) : null;

    /// <summary>A module's status in a few words, a longer explanation, and whether it's worth showing in the title bar.</summary>
    public static (string Text, string Tip, bool Show) Describe(LinkOutcome o)
    {
        var pc = o.Peer?.Name ?? "the other PC";
        return o.Kind switch
        {
            LinkOutcomeKind.Received => ($"latest from {pc}", $"{pc} had newer data, so it was fetched.", true),
            LinkOutcomeKind.Offline => ("not synced: other PC offline", $"{pc} couldn't be reached, so this is the data already on this PC. It may be older.", true),
            LinkOutcomeKind.OpenThere => ($"not synced: open on {pc}", $"Stop it on {pc}, then restart it here to get its latest data. Changing it on both PCs means choosing one copy later.", true),
            LinkOutcomeKind.NeedsChoice => (o.Compare == LinkCompare.FirstSync ? "not synced yet: choose a copy" : "changed on both PCs: choose a copy", "Using this PC's data. Nothing was overwritten. Click to choose.", true),
            LinkOutcomeKind.Failed => ("not synced: something went wrong", o.Detail, true),
            LinkOutcomeKind.UpToDate => ("up to date", "", false),
            _ => ("not linked", "", false),
        };
    }

    /// <summary>Carries out a choice for one module, stopping it first if it's running and starting it again after.</summary>
    public static async Task<LinkOutcome> Resolve(LinkPeer peer, string moduleId, LinkChoice choice, Window? owner)
    {
        var host = ModuleManager.Find(moduleId);
        bool wasRunning = host?.State is ModuleState.Running or ModuleState.Starting;
        if (wasRunning) host!.Stop("Stopped to change which PC's data it uses.");
        var outcome = await Node.Resolve(peer, moduleId, choice);
        SetStatus(moduleId, outcome);
        if (wasRunning) await ModuleManager.StartAsync(host!, owner);
        return outcome;
    }
}
