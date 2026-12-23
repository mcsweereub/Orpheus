using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using Orpheus.Helpers;
using Orpheus.Models;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Widgets;

namespace Orpheus.Views.Pages;

// Panels: their right-click options, adding and removing them, and the ones that do something (apps, search, lights, notes).
public sealed partial class DashView
{
    bool _widgetsStale;
    LightsWidget? _lights;
    string _lightsFrom = "";
    bool _lightsPosting;

    /// <summary>Something a widget on the Widgets page also holds was changed here: it's rebuilt when you leave the dashboard.</summary>
    /// <summary>The lights this page is already talking to, if it is: one bulb takes one caller at a time.</summary>
    internal LightsWidget? Lights => _lights;

    void MarkWidgets() => _widgetsStale = true;

    void RefreshWidgets()
    {
        if (!_widgetsStale) return;
        _widgetsStale = false;
        Main?.Dashboard.Build();
    }

    /// <summary>Handles a panel message. False if it isn't one.</summary>
    async Task<bool> PanelMessage(JsonElement m)
    {
        string id = S(m, "id", 32), type = S(m, "t");
        switch (type)
        {
            case "shown":
                DashData.Shown = Ids(m, "ids").Where(i => DashPanels.TypeOf(i) != null).ToList();
                UpdatePrograms();
                foreach (var k in DashPanels.Ids.Intersect(DashData.Shown).SelectMany(DashPanels.Sources).Distinct()) PostSource(k);
                if (DashData.Shown.Any(i => DashPanels.TypeOf(i) == "apps")) PostLocal("apps");
                UpdateLights();
                DashData.Refresh();
                return true;
            case "opt":
                if (DashPanels.Set(id, S(m, "key"), S(m, "value")))
                {
                    if (id == "countdown") { MarkWidgets(); PostLocal("events"); }
                    if (id == "time") PostLocal("places");
                    PostLocal("setup");
                    foreach (var k in DashPanels.Sources(id)) PostSource(k);
                    if (S(m, "key") == "system") DashData.Refresh(now: true); else DashData.Refresh();
                }
                return true;
            case "note":
                if (DashPanels.SetNote(id, S(m, "text", DashPanels.MaxNote)) && id == "notes") MarkWidgets();
                return true;
            case "panel":
                DashPanels.Add(id, S(m, "type"));
                PostLocal("setup");
                return true;
            case "unpanel":
                DashPanels.Remove(id);
                PostLocal("setup");
                return true;
            case "screen":
                if (S(m, "tier") is "x" or "m" or "s") DashPanels.Screen = S(m, "tier");
                return true;
            case "saved": // layouts saved under a name
                var problem = S(m, "op") switch
                {
                    "save" => DashPanels.SaveLayoutAs(S(m, "name")),
                    "rename" => DashPanels.RenameLayout(id, S(m, "name")),
                    _ => null,
                };
                if (S(m, "op") == "use") DashPanels.UseLayout(id);
                if (S(m, "op") == "undo") DashPanels.UndoLayout();
                if (S(m, "op") == "delete") DashPanels.DeleteLayout(id);
                if (problem != null) Post(new { t = "told", text = problem });
                PostLocal("layouts");
                return true;
            case "find":
                var q = S(m, "q", 60).Trim();
                if (q.Length > 0) Post(new { t = "found", q, list = await DashData.FindSymbols(q) });
                return true;
            case "launch":
                if (ConfigService.Current.Apps.FirstOrDefault(a => a.Id == id) is { } app) Launcher.Launch(app);
                return true;
            case "web":
                var engine = SearchWidget.Engines.FirstOrDefault(e => e.Key == DashPanels.Get(id, "engine", "google"));
                if (engine.Url != null && S(m, "q", 500).Trim() is { Length: > 0 } text) Launcher.OpenWebPage(engine.Url + Uri.EscapeDataString(text));
                return true;
            case "port":
                if (m.TryGetProperty("port", out var pv) && pv.TryGetInt32(out int port) && port is > 0 and < 65536) Launcher.OpenWebPage($"http://localhost:{port}/");
                return true;
            case "stop":
                ModuleManager.Find(id)?.Stop();
                return true;
            case "addmodule":
                ModuleManager.AddInteractive(Main);
                return true;
            case "light":
                int value = m.TryGetProperty("value", out var vv) && vv.TryGetInt32(out var n) ? n : 0;
                switch (S(m, "op"))
                {
                    case "setup": _lights?.OpenSetup(); break;
                    case "add": _lights?.OpenAdd(); break;
                    case "poll": _lights?.PollNow(); break;
                    default: _lights?.Command(S(m, "light", 60), S(m, "op"), value); break;
                }
                return true;
        }
        return false;
    }

    /// <summary>What Claude changed lately. "here" marks what the question on screen did.</summary>
    object Changes() => Agent.AgentJournal.All.TakeLast(20).Select(c => new
    {
        id = c.Id, what = c.What, undone = c.Undone, can = c.Can, why = c.Stuck, here = _askedAt != default && c.At >= _askedAt && c.Session == SessionKey,
    });

    // ------------------------------------------------------------ lights

    /// <summary>Lights are only polled while their panel is on screen. They use the same saved lights and keys as the Smart Lights widget.</summary>
    void UpdateLights()
    {
        bool want = Showing && DashData.Shown.Any(i => DashPanels.TypeOf(i) == "lights");
        var cfg = want ? DashPanels.Store("lights") : null;
        // Set up again on the Widgets page meanwhile: start over with the new list.
        if (_lights != null && (!want || _lights.Config != cfg || _lightsFrom != cfg!.Settings.GetValueOrDefault("lights", "")))
        {
            _lights.Changed -= LightsChanged;
            _lights.Dispose();
            _lights = null;
        }
        if (!want || _lights != null) return;
        _lights = new LightsWidget { Config = cfg!, Host = Main };
        _lights.Initialize();
        _lightsFrom = cfg!.Settings.GetValueOrDefault("lights", "");
        _lights.Changed += LightsChanged;
        LightsChanged();
    }

    void LightsChanged()
    {
        if (_lights == null || _lightsPosting) return;
        var now = _lights.Config.Settings.GetValueOrDefault("lights", "");
        if (now != _lightsFrom) { _lightsFrom = now; MarkWidgets(); }
        _lightsPosting = true; // several changes at once make one message
        Dispatcher.BeginInvoke(() =>
        {
            _lightsPosting = false;
            if (_lights != null) Post(new { t = "local", key = "lights", data = _lights.Snapshot() });
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    // ------------------------------------------------------------ quick launch

    static readonly Dictionary<string, string?> Icons = new();

    static string? Icon(AppEntry app)
    {
        var key = app.IconPath + "|" + app.Path;
        if (Icons.TryGetValue(key, out var have)) return have;
        string? url = null;
        if (IconService.GetIcon(app) is BitmapSource img)
        {
            try
            {
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(img));
                using var ms = new MemoryStream();
                png.Save(ms);
                if (ms.Length < 200_000) url = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or IOException) { }
        }
        return Icons[key] = url;
    }

    /// <summary>The three Quick launch lists. Only names and icons: the page asks for an app by its id, never by a path.</summary>
    static object AppLists()
    {
        var apps = ConfigService.Current.Apps;
        static object One(AppEntry a) => new { id = a.Id, name = a.Name, icon = Icon(a) };
        return new
        {
            favourites = apps.Where(a => a.Favourite).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).Take(60).Select(One),
            recent = apps.Where(a => a.LastLaunched != null).OrderByDescending(a => a.LastLaunched).Take(24).Select(One),
            most = apps.Where(a => a.LaunchCount > 0).OrderByDescending(a => a.LaunchCount).Take(24).Select(One),
        };
    }
}
