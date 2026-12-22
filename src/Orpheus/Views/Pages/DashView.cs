using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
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
public sealed class DashView : UserControl
{
    const string Origin = "https://orpheus-dash.local/";
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly Grid _body = new();
    readonly TextBlock _message;
    readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(10) };
    WebView2? _web;
    bool _initialising, _ready, _today, _testing;
    string? _themeScriptId;

    static DashSettings Settings => ConfigService.Current.Dash;
    MainWindow? Main => Window.GetWindow(this) as MainWindow;

    public DashView()
    {
        _message = Ui.Text("Loading…", 14, "SubTextBrush");
        _message.HorizontalAlignment = HorizontalAlignment.Center;
        _message.VerticalAlignment = VerticalAlignment.Center;
        _message.TextWrapping = TextWrapping.Wrap;
        _message.MaxWidth = 520;
        _body.Children.Add(_message);
        Content = _body;

        // Lives as long as the window, so these are never taken off.
        ThemeService.ThemeChanged += OnThemeChanged;
        DashData.Changed += key => PostSource(key);
        NotificationCenter.Changed += () => Dispatcher.BeginInvoke(() => PostLocal("notes"));
        ModuleManager.ModulesChanged += () => { Hook(); PostLocal("modules"); };
        Hook();
        _tick.Tick += (_, _) => { if (Showing) DashData.Refresh(); };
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
        _today = today;
        try { await EnsureWebView(); }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            _message.Text = "The dashboard needs the Microsoft Edge WebView2 Runtime. Your widgets still work without it (Widgets, in the sidebar). " + ex.Message;
            return;
        }
        Post(new { t = "page", page = today ? "today" : "dashboard" });
    }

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
        try
        {
            var web = new WebView2 { Visibility = Visibility.Hidden };
            EmbeddedWeb.SetBackground(web, "BgColor");
            _body.Children.Add(web);
            await web.EnsureCoreWebView2Async(await EmbeddedWeb.Environment());
            var core = web.CoreWebView2;
            Lockdown(core);
            _themeScriptId = await EmbeddedWeb.ApplyTheme(core, null, runNow: false);
            // Every request is answered from inside the exe, so the page can't reach the network.
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = EmbeddedWeb.Serve(core.Environment, e.Request.Uri, Origin, "dash");
            core.WebMessageReceived += OnMessage;
            core.NavigationCompleted += (_, _) => { web.Visibility = Visibility.Visible; _message.Visibility = Visibility.Collapsed; };
            _web = web;
            core.Navigate(Origin + "dash.html");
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
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_, _) => Dispatcher.BeginInvoke(() => { _ready = false; core.Reload(); });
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
        foreach (var k in new[] { "setup", "modules", "todo", "events", "notes", "places", "speed" }) PostLocal(k);
    }

    /// <summary>Things Orpheus already knows, no fetching needed.</summary>
    void PostLocal(string key)
    {
        if (!_ready) return;
        object? data = key switch
        {
            "setup" => new
            {
                name = ConfigService.Current.DisplayName, order = Settings.Order, hidden = Settings.Hidden,
                market = Settings.Market, mp = Settings.MarketPeriod, fp = Settings.FxPeriod,
                markets = DashData.Markets.Select(m => new { m.Symbol, m.Name }),
                location = DashData.Location()?.Name, claude = Claude.ClaudeCode.FindExe() != null, h24 = true,
            },
            "modules" => ModuleManager.All.Select(h => new { id = h.Entry.Id, name = h.Entry.Name, state = MainWindow.ModuleStateWord(h.State) }),
            "todo" => Todos(),
            "events" => ConfigService.Current.Widgets.Where(w => w.Type == "countdown")
                .Select(w => new { title = w.Settings.GetValueOrDefault("title", ""), date = w.Settings.GetValueOrDefault("date", "") }).Where(e => e.date.Length > 0),
            "notes" => NotificationCenter.Items.Where(n => n.At > DateTime.Now.AddHours(-24)).Take(12)
                .Select(n => new { n.Title, n.Body, n.Source, module = n.ModuleId, at = new DateTimeOffset(n.At).ToUnixTimeMilliseconds() }),
            "places" => Places(),
            "speed" => new { rows = SpeedTestWidget.ReadHistory(Store("speedtest")).TakeLast(30), running = _testing, error = _speedError },
            _ => null,
        };
        Post(new { t = "local", key, data });
    }

    /// <summary>The two places in the World time widget (London and Auckland until it's changed): offset now and at the next 48 hours' steps.</summary>
    static object Places()
    {
        var cfg = ConfigService.Current.Widgets.FirstOrDefault(w => w.Type == "worldtime")?.Settings;
        var ids = new[] { cfg?.GetValueOrDefault("b") ?? "uk", cfg?.GetValueOrDefault("a") ?? "nz" };
        var utc = DateTime.UtcNow;
        return ids.Select(id => WorldTimeWidget.Cities.FirstOrDefault(c => c.Id == id)).Where(c => c.Id != null).Select(c =>
        {
            TimeZoneInfo tz;
            try { tz = TimeZoneInfo.FindSystemTimeZoneById(c.Tz); } catch (TimeZoneNotFoundException) { tz = TimeZoneInfo.Local; }
            return new { city = c.City, offset = tz.GetUtcOffset(utc).TotalMinutes };
        }).ToList();
    }

    /// <summary>The settings a widget of this type keeps its data in: the first one on the Widgets page, or one kept for the dashboard.</summary>
    static WidgetConfig Store(string type)
    {
        if (ConfigService.Current.Widgets.FirstOrDefault(w => w.Type == type) is { } w) return w;
        if (Settings.Stores.FirstOrDefault(s => s.Type == type) is { } s) { s.Settings ??= new(); return s; }
        var made = new WidgetConfig { Type = type };
        Settings.Stores.Add(made);
        return made;
    }

    static List<TodoWidget.TodoItem> Todos()
    {
        try { return JsonSerializer.Deserialize<List<TodoWidget.TodoItem>>(Store("todo").Settings.GetValueOrDefault("items", "[]")) ?? new(); }
        catch (JsonException) { return new(); }
    }

    void SaveTodos(List<TodoWidget.TodoItem> items)
    {
        Store("todo").Settings["items"] = JsonSerializer.Serialize(items);
        ConfigService.Save();
        Main?.Dashboard.Build(); // the To-do widget holds its own copy
        PostLocal("todo");
    }

    // ------------------------------------------------------------ from the page

    static string S(JsonElement m, string name, int max = 200) =>
        m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { } s ? (s.Length > max ? s[..max] : s) : "";

    static List<string> Ids(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Where(x => x.Length is > 0 and < 24 && x.All(char.IsLetterOrDigit)).Distinct().Take(40).ToList() : new();

    static readonly HashSet<string> Pages = new() { "Dashboard", "Today", "Widgets", "Apps", "Settings", "Claude", "Notes", "LocalAI" };

    async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin, StringComparison.Ordinal)) return;
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement.Clone(); } catch (JsonException) { return; }
        if (m.ValueKind != JsonValueKind.Object) return;
        switch (S(m, "t"))
        {
            case "ready":
                _ready = true;
                PostAll();
                DashData.Refresh();
                break;
            case "open":
                var page = S(m, "page");
                if (Pages.Contains(page) || (page.StartsWith("module:") && ModuleManager.Find(page["module:".Length..]) != null)) Main?.Navigate(page);
                break;
            case "search": Main?.OpenSearch(); break;
            case "notifications": Main?.OpenFeed(); break;
            case "start":
                if (ModuleManager.Find(S(m, "id")) is { } host) await ModuleManager.StartAsync(host, Main);
                break;
            case "refresh": DashData.Refresh(now: true); break;
            case "market":
                var symbol = S(m, "symbol");
                if (DashData.Markets.Any(x => x.Symbol == symbol)) Settings.Market = symbol;
                if (DashData.IsPeriod(S(m, "mp"))) Settings.MarketPeriod = S(m, "mp");
                if (DashData.IsPeriod(S(m, "fp"))) Settings.FxPeriod = S(m, "fp");
                ConfigService.SaveSoon();
                PostLocal("setup");
                foreach (var k in DashData.Keys().Where(k => k.StartsWith("m:"))) PostSource(k);
                DashData.Refresh();
                break;
            case "layout":
                Settings.Order = Ids(m, "order");
                Settings.Hidden = Ids(m, "hidden");
                ConfigService.SaveSoon();
                break;
            case "location":
                if (await DashData.PickLocation(Main)) PostLocal("setup");
                break;
            case "todo": Todo(m); break;
            case "speed": await SpeedTest(); break;
            case "ask":
                var text = S(m, "text", 4000).Trim();
                if (text.Length > 0) Main?.AskClaude(text);
                break;
            case "dictate":
                _web?.Focus();
                await Task.Delay(120); // let the text box take the focus first, or voice typing has nowhere to type
                ClaudeView.OpenVoiceTyping();
                break;
        }
    }

    void Todo(JsonElement m)
    {
        var items = Todos();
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
        SaveTodos(items);
    }

    string? _speedError;

    async Task SpeedTest()
    {
        if (_testing) return;
        _testing = true;
        PostLocal("speed");
        try { _speedError = await SpeedTestWidget.RunOnce(Store("speedtest")); }
        finally { _testing = false; }
        PostLocal("speed");
    }

#if DEBUG
    /// <summary>Capture and checks: runs a script in the page and returns its result as JSON.</summary>
    internal async Task<string> TestScript(string js) => _web?.CoreWebView2 is { } core ? await core.ExecuteScriptAsync(js) : "null";
    internal bool TestReady => _ready;
#endif
}
