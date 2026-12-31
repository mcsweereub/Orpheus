using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Orpheus.Helpers;
using Orpheus.Modules;
using Orpheus.Services;

namespace Orpheus.Widgets;

/// <summary>Small building blocks shared by the lights, settings and the dashboard's data.</summary>
public static class WidgetKit
{
    // Status colours come from the theme (each scheme tunes them to pass 4.5:1 on its own background).
    public static Brush Up => ThemeService.Brush("SuccessBrush");
    public static Brush Down => ThemeService.Brush("DangerBrush");
    public static Brush Amber => ThemeService.Brush("WarningBrush");
    public static Brush Grey => ThemeService.Brush("OffBrush");

    public static Brush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    /// <summary>For public web APIs: a generic client name, nothing about the user.</summary>
    public static readonly HttpClient Web = MakeWeb();

    static HttpClient MakeWeb()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 4 * 1024 * 1024 };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Orpheus/1.0");
        return h;
    }

    /// <summary>Centred message with an optional button, for empty and error states.</summary>
    public static FrameworkElement Message(string text, string? action = null, Action? onAction = null)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        var t = Ui.Text(text, 13, "SubTextBrush");
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.TextAlignment = TextAlignment.Center;
        sp.Children.Add(t);
        if (action != null)
        {
            var b = new Button { Content = action, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(12, 4, 12, 4) };
            b.Click += (_, _) => onAction?.Invoke();
            sp.Children.Add(b);
        }
        return sp;
    }

    public static Ellipse Dot(Brush fill, double size = 8) =>
        new() { Width = size, Height = size, Fill = fill, VerticalAlignment = VerticalAlignment.Center };

    // ---------- location (shared with the Weather widget) ----------

    public record Place(double Lat, double Lon, string Name);

    /// <summary>The settings' own location if set, otherwise the old Weather widget's, otherwise null.</summary>
    public static Place? LocationFor(Models.WidgetConfig own)
    {
        if (Read(own) is { } p) return p;
        foreach (var w in ConfigService.Current.Widgets.Where(w => w.Type == "weather"))
            if (Read(w) is { } wp) return wp;
        return null;
    }

    internal static Place? Read(Models.WidgetConfig c) =>
        c.Settings.TryGetValue("lat", out var la) && c.Settings.TryGetValue("lon", out var lo) &&
        double.TryParse(la, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) &&
        double.TryParse(lo, NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) &&
        Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180
            ? new Place(lat, lon, c.Settings.GetValueOrDefault("place") ?? "")
            : null;

    /// <summary>Asks for a town and stores it on the widget (Open-Meteo geocoding, no key).</summary>
    public static async Task<bool> PickLocation(Window? owner, Models.WidgetConfig cfg)
    {
        var city = HubDialog.Prompt(owner, "Location", "Which town or city?", cfg.Settings.GetValueOrDefault("place") ?? "", "e.g. London");
        if (string.IsNullOrWhiteSpace(city)) return false;
        try
        {
            var json = await Web.GetStringAsync($"https://geocoding-api.open-meteo.com/v1/search?count=1&language=en&name={Uri.EscapeDataString(city.Trim())}");
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("results", out var res) || res.GetArrayLength() == 0)
            {
                HubDialog.Alert(owner, "Location", $"Couldn't find \"{city}\".");
                return false;
            }
            var r = res[0];
            cfg.Settings["lat"] = r.GetProperty("latitude").GetDouble().ToString(CultureInfo.InvariantCulture);
            cfg.Settings["lon"] = r.GetProperty("longitude").GetDouble().ToString(CultureInfo.InvariantCulture);
            var name = r.GetProperty("name").GetString() ?? city;
            if (r.TryGetProperty("country_code", out var cc)) name += ", " + cc.GetString();
            cfg.Settings["place"] = name;
            ConfigService.SaveSoon();
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            HubDialog.Alert(owner, "Location", "Couldn't reach the location service. " + ex.Message);
            return false;
        }
    }
}

/// <summary>Calls a hub module's own API (loopback only, with its session token), for widgets.</summary>
public static class ModuleApi
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 8 * 1024 * 1024,
    };

    public static Task<string> GetAsync(ModuleHost h, string path) => SendAsync(h, HttpMethod.Get, path);
    public static Task<string> DeleteAsync(ModuleHost h, string path) => SendAsync(h, HttpMethod.Delete, path);

    /// <summary>Calls the API with an optional JSON body. Throws HttpRequestException with the module's own reason if it refuses.</summary>
    public static async Task<string> SendAsync(ModuleHost h, HttpMethod method, string path, System.Text.Json.Nodes.JsonNode? body = null)
    {
        if (h.State != ModuleState.Running) throw new InvalidOperationException($"{h.Entry.Name} isn't running.");
        if (!path.StartsWith("/api/", StringComparison.Ordinal) || path.Contains("..")) throw new ArgumentException("Bad module path.");
        using var req = new HttpRequestMessage(method, h.Origin + path);
        if (body != null) req.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        req.Headers.Add("X-Hub-Token", h.Token);
        using var resp = await Http.SendAsync(req);
        var text = await resp.Content.ReadAsStringAsync();
        if (resp.IsSuccessStatusCode) return text;
        string? why = null;
        try { why = (System.Text.Json.Nodes.JsonNode.Parse(text) as System.Text.Json.Nodes.JsonObject)?["error"]?.ToString(); } catch (JsonException) { }
        throw new HttpRequestException(why ?? $"{h.Entry.Name} answered {(int)resp.StatusCode}.", null, resp.StatusCode);
    }
}
