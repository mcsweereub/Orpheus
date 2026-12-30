using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Orpheus.Controls;
using Orpheus.Helpers;
using Orpheus.Models;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Widgets;

namespace Orpheus.Views.Pages;

/// <summary>
/// The dashboard ("Cortex") and Today: one page from inside the exe, drawn in an embedded browser with no network access.
/// It only shows what <see cref="DashData"/> hands it and asks for a short list of things (open a page, start a module, tick
/// a to-do, change a period...), each checked here. Modules keep their own pages; nothing is edited in them from here.
/// </summary>
public sealed partial class DashView : UserControl
{
    const string Origin = "https://orpheus-dash.local/";
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly Grid _body = new();
    readonly LoadingCover _cover = new();
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(10) };
    readonly DispatcherTimer _programs = new();
    WebView2? _web;
    /// <summary>The greeting for Orpheus's top bar ("" when the page says it itself), and how far in the page's panels start.</summary>
    public event Action<string, double>? Greets;
    bool _initialising, _ready, _today, _testing;
    string? _themeScriptId;

    static DashSettings Settings => ConfigService.Current.Dash;
    MainWindow? Main => Window.GetWindow(this) as MainWindow;

    public DashView()
    {
        _body.Children.Add(_cover);
        Content = _body;

        // Lives as long as the window, so these are never taken off.
        ThemeService.ThemeChanged += OnThemeChanged;
        DashData.Changed += key => PostSource(key);
        NotificationCenter.Changed += () => Dispatcher.BeginInvoke(() => PostLocal("notes"));
        ModuleManager.ModulesChanged += () => { Hook(); PostLocal("modules"); };
        ConfigService.AppsChanged += () => Dispatcher.BeginInvoke(() => { if (Showing) PostLocal("apps"); });
        // Whatever Claude changes, or you undo.
        DashPanels.Outside += () =>
        {
            foreach (var k in new[] { "setup", "todo", "events", "places", "layouts" }) PostLocal(k);
            foreach (var k in DashData.Shown.SelectMany(DashPanels.Sources).Distinct().ToList()) PostSource(k);
            UpdateLights();
        };
        LocalAi.LocalUse.Changed += () => Dispatcher.BeginInvoke(() => PostSource("localuse"));
        Agent.AgentJournal.Changed += () => PostLocal("changes");
        Hook();
        _tick.Tick += (_, _) => { if (Showing) DashData.Refresh(); };
        _programs.Tick += (_, _) => ReadPrograms();
        IsVisibleChanged += (_, _) => UpdateShowing();
        Loaded += (_, _) => { if (Main is { } w) { w.StateChanged -= OnWindowState; w.StateChanged += OnWindowState; } };
    }

    bool Showing => IsVisible && Main?.WindowState != WindowState.Minimized;
    void OnWindowState(object? s, EventArgs e) => UpdateShowing();

    void UpdateShowing()
    {
        _tick.IsEnabled = Showing;
        Post(new { t = "showing", on = Showing }); // the core stops drawing while nobody can see it
        if (Showing && _ready) { DashData.Refresh(); PostLocals(); }
        UpdateLights();
        UpdatePrograms();
        if (!Showing) { Quieten(); if (_today && _ready) NotificationCenter.MarkAllRead(); }
    }

    /// <summary>The busiest programs are only looked up while their panel is on screen: once a second in, then every four.</summary>
    void UpdatePrograms()
    {
        bool on = Showing && _ready && !_today && DashData.Shown.Contains("pc");
        if (on == _programs.IsEnabled) return;
        _programs.Interval = TimeSpan.FromSeconds(1);
        _programs.IsEnabled = on;
        if (on) Task.Run(() => Programs.Read(restart: true));
    }

    async void ReadPrograms()
    {
        _programs.Interval = TimeSpan.FromSeconds(4);
        if (await Task.Run(() => Programs.Read()) is { } r && _programs.IsEnabled) Post(new { t = "local", key = "programs", data = r });
    }

    readonly HashSet<ModuleHost> _hooked = new();
    void Hook()
    {
        foreach (var h in ModuleManager.All)
            if (_hooked.Add(h)) h.StateChanged += () => Dispatcher.BeginInvoke(() =>
            {
                PostLocal("modules");
                if (h.State == ModuleState.Running && Showing) DashData.Refresh();
            });
    }

    public async void Show(bool today)
    {
        if (_today && !today) NotificationCenter.MarkAllRead(); // you've had them in front of you
        _today = today;
        try { await EnsureWebView(); }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            _cover.Say("Can't show the dashboard", "It needs the Microsoft Edge WebView2 Runtime. Everything else in Orpheus works without it. " + ex.Message);
            return;
        }
        Post(new { t = "page", page = today ? "today" : "dashboard" });
        UpdatePrograms();
    }

    /// <summary>From the profile menu: "add" a widget, "arrange", "layouts" or "refresh".</summary>
    public void Do(string what) => Dispatcher.BeginInvoke(() =>
    {
        _web?.Focus(); // so the arrow keys and Esc work in what opens
        Post(new { t = "do", what });
    }, DispatcherPriority.ContextIdle); // once the menu has gone, or it takes the focus back

    /// <summary>Settings were replaced (a backup was restored): send everything again.</summary>
    public void Reload() { if (_ready) PostAll(); }

    void OnThemeChanged() => Dispatcher.BeginInvoke(async () =>
    {
        if (_web?.CoreWebView2 is not { } core) return;
        _themeScriptId = await EmbeddedWeb.ApplyTheme(core, _themeScriptId, runNow: true);
        EmbeddedWeb.SetBackground(_web, "BgColor");
    });

    async Task EnsureWebView()
    {
        if (_web != null || _initialising) return;
        _initialising = true;
        _cover.Busy("Opening the dashboard…");
        try
        {
            var web = new WebView2 { Visibility = Visibility.Hidden };
            EmbeddedWeb.SetBackground(web, "BgColor");
            _body.Children.Add(web);
            await web.EnsureCoreWebView2Async(await EmbeddedWeb.Environment());
            var core = web.CoreWebView2;
            Lockdown(core);
            _themeScriptId = await EmbeddedWeb.ApplyTheme(core, null, runNow: false);
#if DEBUG
            if (ConfigService.IsScratch) await core.AddScriptToExecuteOnDocumentCreatedAsync(NoMicrophone);
#endif
            // Every request is answered from inside the exe, so the page can't reach the network.
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = EmbeddedWeb.Serve(core.Environment, e.Request.Uri, Origin, "dash");
            core.WebMessageReceived += OnMessage;
            _web = web;
            _cover.Load(web, "the dashboard", () => Origin + "dash.html");
        }
        finally { _initialising = false; }
    }

    void Lockdown(CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreHostObjectsAllowed = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsZoomControlEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
#if !DEBUG
        s.AreDevToolsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
#endif
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(Origin, StringComparison.Ordinal)) e.Cancel = true; };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        // The microphone, only for this page, only between a click on the Swarm and the end of that question. Nothing else, ever.
        core.PermissionRequested += (_, e) =>
        {
            e.State = e.PermissionKind == CoreWebView2PermissionKind.Microphone && _micAllowed && e.Uri.StartsWith(Origin, StringComparison.Ordinal)
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
            e.SavesInProfile = false;
        };
        core.ProcessFailed += (_, _) => Dispatcher.BeginInvoke(() => { _ready = false; Quieten(); if (_web != null) _cover.Load(_web, "the dashboard", () => Origin + "dash.html"); });
    }

    // ------------------------------------------------------------ to the page

    void Post(object message)
    {
        if (!_ready || _web?.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json)); }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
    }

    void PostSource(string key) => Post(new { t = "data", key, value = DashData.Read(key) });

    void PostAll()
    {
        Post(new { t = "page", page = _today ? "today" : "dashboard" });
        PostLocals();
        foreach (var k in DashData.Keys()) PostSource(k);
        Post(new { t = "showing", on = Showing });
    }

    void PostLocals()
    {
        foreach (var k in new[] { "setup", "modules", "todo", "events", "notes", "places", "speed", "voice", "changes", "layouts" }) PostLocal(k);
    }

    /// <summary>Things Orpheus already knows, no fetching needed.</summary>
    void PostLocal(string key)
    {
        if (!_ready) return;
        object? data = key switch
        {
            "setup" => new
            {
                name = ConfigService.Current.DisplayName, orders = new { m = Settings.Order, x = Settings.WideOrder ?? Settings.Order }, hiddens = new { m = Settings.Hidden, x = Settings.WideHidden ?? Settings.Hidden }, wide = Settings.WideHidden != null, spots = Settings.Spots, hero = Settings.Hero, placed = Settings.Placed,
                panels = DashPanels.Ids.Select(DashPanels.Describe),
                cities = WorldTimeWidget.Cities.Select(c => new { id = c.Id, city = c.City }),
                engines = SearchWidget.Engines.Select(e => new { e.Key, e.Name }),
                markets = DashData.Markets.Select(m => new { m.Symbol, m.Name }),
                location = DashData.Location()?.Name, claude = Claude.ClaudeCode.FindExe() != null, h24 = true,
            },
            "modules" => ModuleManager.All.Select(h => new { id = h.Entry.Id, name = h.Entry.Name, state = h.State.ToString().ToLowerInvariant(), word = MainWindow.ModuleStateWord(h.State) }),
            "todo" => DashPanels.Todos(),
            "changes" => Changes(),
            "layouts" => DashPanels.Layouts.Select(l => new { l.Id, l.Name, side = DashPanels.SideOf(l.Screen), on = DashPanels.IsNow(l) }),
            "events" => ConfigService.Current.Widgets.Where(w => w.Type == "countdown").Select(w => w.Settings)
                .Concat(DashPanels.Ids.Where(i => DashPanels.TypeOf(i) == "countdown").Select(i => new Dictionary<string, string> { ["title"] = DashPanels.Get(i, "title"), ["date"] = DashPanels.Get(i, "date") }))
                .Select(s => new { title = s.GetValueOrDefault("title", ""), date = s.GetValueOrDefault("date", "") }).Where(e => e.date.Length > 0).Distinct(),
            "apps" => AppLists(),
            "voice" => VoiceState(),
            "notes" => NotificationCenter.Items.Take(60)
                .Select(n => new { n.Title, n.Body, n.Source, module = n.ModuleId, n.Read, at = new DateTimeOffset(n.At).ToUnixTimeMilliseconds() }),
            "places" => DashPanels.Places("time"),
            "speed" => new { rows = SpeedTestWidget.ReadHistory(DashPanels.Store("speedtest")).TakeLast(30), running = _testing, error = _speedError, step = _speedStep.What, done = _speedStep.Percent },
            _ => null,
        };
        Post(new { t = "local", key, data });
    }

    // ------------------------------------------------------------ from the page

    static string S(JsonElement m, string name, int max = 200) =>
        m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s ? (s.Length > max ? s[..max] : s) : "";

    static List<string> Ids(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => x.Length is > 0 and < 24 && x.All(char.IsLetterOrDigit)).Distinct().Take(80).ToList() : new();

    static readonly HashSet<string> Pages = new() { "Dashboard", "Today", "Apps", "Settings", "Settings:Keys", "Settings:Setup", "Claude", "Notes", "LocalAI" };

    async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin, StringComparison.Ordinal)) return;
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement.Clone(); } catch (JsonException) { return; }
        if (m.ValueKind != JsonValueKind.Object) return;
        if (await PanelMessage(m) || await VoiceMessage(m)) return;
        switch (S(m, "t"))
        {
            case "ready":
                _ready = true;
                PostAll();
                UpdatePrograms();
                if (_openTraining) { _openTraining = false; OpenTraining(); }
                Orpheus.Voice.VoiceEngine.Prepare();
                DashData.Refresh();
                break;
            case "greet":
                Greets?.Invoke(S(m, "text", 200), m.TryGetProperty("left", out var left) && left.TryGetDouble(out var px) ? Math.Clamp(px, 0, 200) : 24);
                break;
            case "open":
                var page = S(m, "page");
                if (Pages.Contains(page) || (page.StartsWith("module:") && ModuleManager.Find(page["module:".Length..]) != null)) Main?.Navigate(page);
                break;
            case "search": Main?.OpenSearch(); break;
            case "pr": PullRequests.Open(DashData.Cached("prs"), S(m, "url", 300)); break;
            case "prs": PullRequests.Browser(PullRequests.AllUrl); break;
            case "clearnotes": NotificationCenter.Clear(); break;
            case "start":
                if (ModuleManager.Find(S(m, "id")) is { } host) await ModuleManager.StartAsync(host, Main);
                break;
            case "refresh":
                DashData.Refresh(now: true);
                // The page shows a panel you try again as loading. One that isn't being fetched (asked for a moment ago) keeps its error.
                foreach (var k in DashData.FailedAndIdle()) PostSource(k);
                break;
            case "layout":
                DashPanels.SaveLayout(S(m, "side"), Ids(m, "order"), Ids(m, "hidden"), m.TryGetProperty("spots", out var sp) ? sp : default, m.TryGetProperty("auto", out var au) && au.ValueKind == JsonValueKind.True,
                    m.TryGetProperty("hero", out var he) ? he : default, m.TryGetProperty("placed", out var pl) ? pl : default);
                PostLocal("layouts");
                break;
            case "location":
                if (await DashPanels.PickLocation(Main, S(m, "id", 32))) PostLocal("setup");
                break;
            case "todo": Todo(m); break;
            case "undo":
                var (_, told) = await Agent.AgentJournal.Flip(S(m, "id", 12), Main);
                Post(new { t = "told", text = told });
                break;
            case "changes": Agent.ChangesDialog.Show(Main); break;
            case "speed": await SpeedTest(); break;
            case "dictate":
                _web?.Focus();
                await Task.Delay(120); // let the text box take the focus first, or voice typing has nowhere to type
                ClaudeView.OpenVoiceTyping();
                break;
        }
    }

    void Todo(JsonElement m)
    {
        var items = DashPanels.Todos();
        int i = m.TryGetProperty("i", out var iv) && iv.TryGetInt32(out var n) ? n : -1;
        // The text comes too, so a list that changed meanwhile never loses the wrong one.
        bool Same() => i >= 0 && i < items.Count && items[i].Text == S(m, "text", 500);
        switch (S(m, "op"))
        {
            case "add" when S(m, "text", 500).Trim() is { Length: > 0 } text: items.Add(new TodoWidget.TodoItem { Text = text }); break;
            case "tick" when Same(): items[i].Done = !items[i].Done; break;
            case "remove" when Same(): items.RemoveAt(i); break;
            default: PostLocal("todo"); return;
        }
        DashPanels.SaveTodos(items);
    }

    string? _speedError;
    (string What, int Percent) _speedStep;

    async Task SpeedTest()
    {
        if (_testing) return;
        _testing = true;
        _speedStep = ("", 0);
        PostLocal("speed");
        try
        {
            _speedError = await SpeedTestWidget.RunOnce(DashPanels.Store("speedtest"), (what, done) =>
            {
                var now = (what, (int)(done * 20) * 5); // twenty steps are enough to see it move
                if (now == _speedStep) return;
                _speedStep = now;
                PostLocal("speed");
            });
        }
        finally { _testing = false; }
        PostLocal("speed");
    }

#if DEBUG
    /// <summary>Capture and checks: runs a script in the page and returns its result as JSON.</summary>
    internal async Task<string> TestScript(string js) => _web?.CoreWebView2 is { } core ? await core.ExecuteScriptAsync(js) : "null";
    internal bool TestReady => _ready;

    /// <summary>With test data the page gets a silent stand-in for the microphone, so no check can ever open the real one.</summary>
    const string NoMicrophone = "navigator.mediaDevices.getUserMedia=async()=>{window.__fakeMic=true;return new AudioContext().createMediaStreamDestination().stream};";

    /// <summary>Checks play their own sound: the page's (silent) microphone is ignored.</summary>
    internal bool TestSound;
    internal void TestHear(byte[] pcm) => _dictation?.Add(pcm);

    /// <summary>A real mouse click in the page (scripts' clicks don't count as yours, so they can't start sound or the microphone).</summary>
    internal async Task TestClick(string selector, string button = "left")
    {
        if (_web?.CoreWebView2 is not { } core) return;
        var at = JsonDocument.Parse(await core.ExecuteScriptAsync($"(()=>{{const e=document.querySelector({JsonSerializer.Serialize(selector)});if(!e)return null;e.scrollIntoView({{block:'center'}});const r=e.getBoundingClientRect();return [r.left+r.width/2,r.top+Math.min(r.height/2,60)]}})()")).RootElement;
        if (at.ValueKind != JsonValueKind.Array) throw new InvalidOperationException("nothing to click: " + selector);
        await Task.Delay(120);
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x = at[0].GetDouble(), y = at[1].GetDouble(), button, clickCount = 1 }));
    }

    /// <summary>A real drag, from a point in an element (as fractions of its size) by so many pixels.</summary>
    internal async Task TestDrag(string selector, double fx, double fy, double dx, double dy, string? picture = null)
    {
        if (_web?.CoreWebView2 is not { } core) return;
        var at = JsonDocument.Parse(await core.ExecuteScriptAsync($"(()=>{{const r=document.querySelector({JsonSerializer.Serialize(selector)}).getBoundingClientRect();return [r.left+r.width*{fx},r.top+r.height*{fy}]}})()")).RootElement;
        double x = at[0].GetDouble(), y = at[1].GetDouble();
        Task Mouse(string type, double k) => core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x = x + dx * k, y = y + dy * k, button = "left", buttons = type == "mouseReleased" ? 0 : 1, clickCount = 1 }));
        await Mouse("mousePressed", 0);
        for (int i = 1; i <= 12; i++) { await Mouse("mouseMoved", i / 12.0); await Task.Delay(25); }
        if (picture != null) { await Task.Delay(300); await TestPicture(picture); }
        await Mouse("mouseReleased", 1);
        await Task.Delay(400);
    }

    internal async Task TestPicture(string path)
    {
        if (_web?.CoreWebView2 is not { } core) return;
        using var f = System.IO.File.Create(path);
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, f);
    }
#endif
}
