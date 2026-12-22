using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Threading;
using Orpheus.Interop;
using Orpheus.LocalAi;
using Orpheus.Models;
using Orpheus.Modules;
using Orpheus.Widgets;

namespace Orpheus.Services;

/// <summary>
/// What the dashboard and Today page show. Each source (weather, a market, a module's API...) is fetched on its own
/// timetable while a page is on screen, and the last answer is kept in %LOCALAPPDATA%\Orpheus\dash-cache.json so the
/// panels fill at once next time. Module data is only read while that module is running: nothing here starts one, and a
/// stopped module's panel shows its last figures with their age. Everything runs on the UI thread; only the waiting is async.
/// </summary>
public static class DashData
{
    sealed class Entry
    {
        public DateTime At { get; set; }
        public JsonNode? Data { get; set; }
    }

    static Dictionary<string, Entry> _cache = new();
    static readonly Dictionary<string, string> Errors = new();
    static readonly Dictionary<string, DateTime> Tried = new();
    static readonly HashSet<string> Busy = new();
    static bool _loaded;

    /// <summary>A source has new data or a new error.</summary>
    public static event Action<string>? Changed;

    static string CachePath => Path.Combine(ConfigService.LocalDataDir, "dash-cache.json");
    static DashSettings Settings => ConfigService.Current.Dash;

    // ------------------------------------------------------------ sources

    /// <summary>Module data, by key: which module, its API path, and which parts are kept.</summary>
    static readonly (string Key, string Module, string Path, Func<JsonNode, JsonNode?> Trim)[] ModuleSources =
    {
        ("nightstate", "nightshift", "/api/state", n => Pick(n, "counts", "usage", "caps", "settings", "totals")),
        ("money", "finigan", "/api/overview", n => Pick(n, "empty", "month", "day", "days_in_month", "last_date", "days_old", "is_current", "kpis", "pace", "budgets", "left_to_spend", "per_day")),
        ("habits", "momentum", "/api/habits", n => Pick(n, "habits")),
        ("habitsToday", "momentum", "/api/today", n => Pick(n, "due", "done")),
        ("deals", "dealer", "/api/deals?show=rated&sort=score", n => n["deals"] is JsonArray a ? new JsonArray(a.Take(6).Select(d => Pick(d!, "destination", "origin_airport", "price", "currency", "baseline", "discount", "grade", "depart_date", "return_date")).ToArray()) : null),
        ("cards", "scholar", "/api/today", n => Pick(n, "cards")),
    };

    static JsonNode? Pick(JsonNode n, params string[] keys)
    {
        if (n is not JsonObject o) return null;
        var r = new JsonObject();
        foreach (var k in keys) if (o[k] is { } v) r[k] = v.DeepClone();
        return r;
    }

    /// <summary>Yahoo Finance symbols the page may ask for (it can't make Orpheus fetch anything else).</summary>
    public static readonly (string Symbol, string Name)[] Markets =
    {
        ("^GSPC", "S&P 500"), ("^FTSE", "FTSE 100"), ("^IXIC", "Nasdaq"), ("GC=F", "Gold"), ("BTC-USD", "Bitcoin"),
    };
    public static readonly string[] Currencies = { "GBPNZD=X", "GBPUSD=X" };
    static readonly Dictionary<string, (string Range, string Interval)> Periods = new()
    {
        ["1D"] = ("1d", "15m"), ["1W"] = ("5d", "60m"), ["1M"] = ("1mo", "1d"), ["3M"] = ("3mo", "1d"), ["1Y"] = ("1y", "1wk"), ["5Y"] = ("5y", "1mo"),
    };
    public static bool IsPeriod(string p) => Periods.ContainsKey(p);

    /// <summary>Fetches whatever is due. Called when a page opens and every few seconds while it's showing.</summary>
    public static void Refresh(bool now = false)
    {
        Load();
        if (Location() != null) _ = Fetch("weather", TimeSpan.FromMinutes(20), Weather, now);
        _ = Market(Settings.Market, Settings.MarketPeriod, now);
        foreach (var c in Currencies) _ = Market(c, Settings.FxPeriod, now);
        if (NightShiftCli.FindExe() != null) _ = Fetch("jobs", TimeSpan.FromSeconds(60), Jobs, now);
        foreach (var (key, module, path, trim) in ModuleSources)
            if (ModuleManager.Find(module) is { State: ModuleState.Running } host)
                _ = Fetch(key, TimeSpan.FromMinutes(2), async () => JsonNode.Parse(await ModuleApi.GetAsync(host, path)) is { } n ? trim(n) : null, now);
    }

    static Task Market(string symbol, string period, bool now) =>
        Fetch($"m:{symbol}:{period}", TimeSpan.FromMinutes(period == "1D" ? 3 : 15), () => Yahoo(symbol, period), now);

    static async Task Fetch(string key, TimeSpan every, Func<Task<JsonNode?>> get, bool now)
    {
        // A failed try waits its turn too (half a minute at most), so a broken source isn't hammered.
        var wait = Errors.ContainsKey(key) ? TimeSpan.FromSeconds(Math.Min(30, every.TotalSeconds)) : every;
        if (Busy.Contains(key) || (Tried.TryGetValue(key, out var t) && DateTime.Now - t < (now ? TimeSpan.FromSeconds(5) : wait))) return;
        Busy.Add(key);
        Tried[key] = DateTime.Now;
        try
        {
            if (await get() is { } data) _cache[key] = new Entry { At = DateTime.Now, Data = data };
            Errors.Remove(key);
            SaveSoon();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException
                                       or KeyNotFoundException or ArgumentException or FormatException or IndexOutOfRangeException)
        {
            Errors[key] = ex is HttpRequestException or TaskCanceledException ? "Couldn't reach it just now." : "Got an answer Orpheus couldn't read.";
        }
        finally { Busy.Remove(key); }
        Changed?.Invoke(key);
    }

    static WidgetConfig LocationHolder => new() { Settings = Settings.Weather };
    public static WidgetKit.Place? Location() => WidgetKit.LocationFor(LocationHolder);
    public static async Task<bool> PickLocation(System.Windows.Window? owner)
    {
        if (!await WidgetKit.PickLocation(owner, LocationHolder)) return false;
        Tried.Remove("weather");
        Refresh();
        return true;
    }

    static async Task<JsonNode?> Weather()
    {
        if (Location() is not { } p) return null;
        string N(double v) => v.ToString(CultureInfo.InvariantCulture);
        var n = JsonNode.Parse(await WidgetKit.Web.GetStringAsync(
            $"https://api.open-meteo.com/v1/forecast?latitude={N(p.Lat)}&longitude={N(p.Lon)}&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m,is_day" +
            "&hourly=temperature_2m,precipitation_probability&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto&forecast_days=7"));
        if (n?["current"] is not JsonObject cur) return null;
        Controls.Backgrounds.WeatherNow.Set(cur["weather_code"]!.GetValue<int>(), cur["is_day"]?.GetValue<int>() != 0, cur["wind_speed_10m"]!.GetValue<double>());
        var r = Pick(n, "current", "daily")!;
        // Only today and tomorrow are drawn hour by hour.
        r["hourly"] = new JsonObject
        {
            ["temp"] = new JsonArray(n["hourly"]!["temperature_2m"]!.AsArray().Take(49).Select(v => v?.DeepClone()).ToArray()),
            ["rain"] = new JsonArray(n["hourly"]!["precipitation_probability"]!.AsArray().Take(49).Select(v => v?.DeepClone()).ToArray()),
        };
        r["place"] = p.Name;
        return r;
    }

    static async Task<JsonNode?> Yahoo(string symbol, string period)
    {
        var (range, interval) = Periods[period];
        using var doc = JsonDocument.Parse(await WidgetKit.Web.GetStringAsync($"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(symbol)}?range={range}&interval={interval}"));
        var res = doc.RootElement.GetProperty("chart").GetProperty("result")[0];
        var meta = res.GetProperty("meta");
        var close = res.GetProperty("indicators").GetProperty("quote")[0].GetProperty("close").EnumerateArray().ToList();
        var stamps = res.GetProperty("timestamp").EnumerateArray().ToList();
        JsonArray t = new(), v = new();
        for (int i = 0; i < Math.Min(close.Count, stamps.Count); i++)
            if (close[i].ValueKind == JsonValueKind.Number) { t.Add(stamps[i].GetInt64()); v.Add(Math.Round(close[i].GetDouble(), 5)); }
        if (v.Count < 2) throw new KeyNotFoundException();
        double price = meta.TryGetProperty("regularMarketPrice", out var rp) ? rp.GetDouble() : v[^1]!.GetValue<double>();
        // Today's change is against the last close; longer periods against their first point.
        double from = period == "1D" && meta.TryGetProperty("chartPreviousClose", out var pc) ? pc.GetDouble() : v[0]!.GetValue<double>();
        return new JsonObject { ["price"] = price, ["from"] = from, ["currency"] = meta.TryGetProperty("currency", out var cu) ? cu.GetString() : "", ["t"] = t, ["v"] = v };
    }

    /// <summary>Night Shift's jobs, from its command line, so this works while its page is stopped. Ideas are left out.</summary>
    static async Task<JsonNode?> Jobs()
    {
        var (jobs, error) = await NightShiftCli.List();
        if (jobs == null) throw new InvalidOperationException(error);
        var a = new JsonArray();
        foreach (var j in jobs.OfType<JsonObject>())
        {
            if (j["status"]?.GetValue<string>() == "idea") continue;
            var o = (JsonObject)Pick(j, "id", "title", "status", "kind", "cost_usd", "turns", "budget", "started_at", "finished_at", "branch", "review", "repo", "error", "progress")!;
            long tokens = 0;
            if (j["local_result"] is JsonObject lr && lr["calls"] is JsonArray calls)
                foreach (var c in calls) tokens += (long)((double?)c?["prompt_tokens"] ?? 0) + (long)((double?)c?["output_tokens"] ?? 0);
            o["local_tokens"] = tokens;
            a.Add(o);
        }
        return a;
    }

    // ------------------------------------------------------------ this PC, sampled once a minute while Orpheus runs

    const int KeepSamples = 24 * 60;
    static DispatcherTimer? _pc;
    static long _idle, _kernel, _user;
    static int _sinceSave;

    public static void StartSampling()
    {
        if (_pc != null) return;
        Load();
        Native.GetSystemTimes(out _idle, out _kernel, out _user);
        _pc = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; // the first reading comes quickly
        _pc.Tick += (_, _) => { _pc.Interval = TimeSpan.FromMinutes(1); Sample(); };
        _pc.Start();
    }

    static void Sample()
    {
        if (!Native.GetSystemTimes(out var idle, out var kernel, out var user)) return;
        long busy = kernel - _kernel + (user - _user), free = idle - _idle; // kernel time includes idle time
        (_idle, _kernel, _user) = (idle, kernel, user);
        int cpu = busy <= 0 ? 0 : (int)Math.Clamp(100.0 * (busy - free) / busy, 0, 100);
        int mem = MemoryWatch.Now() is { TotalMb: > 0 } m ? (int)(100 * (m.TotalMb - m.FreeMb) / m.TotalMb) : 0;
        int disk = 0;
        try { var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\"); disk = (int)(100 * (d.TotalSize - d.TotalFreeSpace) / Math.Max(1, d.TotalSize)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var a = _cache.TryGetValue("pc", out var e) && e.Data is JsonArray old ? old : new JsonArray();
        a.Add(new JsonArray(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), cpu, mem, disk));
        while (a.Count > KeepSamples) a.RemoveAt(0);
        _cache["pc"] = new Entry { At = DateTime.Now, Data = a };
        if (++_sinceSave >= 10) { _sinceSave = 0; SaveSoon(); }
        Changed?.Invoke("pc");
    }

    // ------------------------------------------------------------ reading and cache

    /// <summary>One source as the page wants it: { data, at (unix ms), error }.</summary>
    public static object Read(string key)
    {
        Load();
        var e = _cache.GetValueOrDefault(key);
        return new { data = e?.Data, at = e == null ? 0 : new DateTimeOffset(e.At).ToUnixTimeMilliseconds(), error = Errors.GetValueOrDefault(key) };
    }

    /// <summary>Everything the page can use now (market history only for the periods it's showing).</summary>
    public static IEnumerable<string> Keys()
    {
        yield return "weather";
        yield return "jobs";
        yield return "pc";
        yield return $"m:{Settings.Market}:{Settings.MarketPeriod}";
        foreach (var c in Currencies) yield return $"m:{c}:{Settings.FxPeriod}";
        foreach (var s in ModuleSources) yield return s.Key;
    }

    static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (File.Exists(CachePath) && new FileInfo(CachePath).Length < 8 * 1024 * 1024)
                _cache = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(CachePath)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { _cache = new(); }
    }

    static DispatcherTimer? _save;

    static void SaveSoon()
    {
        if (_save == null)
        {
            _save = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            _save.Tick += (_, _) => Save();
        }
        if (!_save.IsEnabled) _save.Start();
    }

    public static void Save()
    {
        _save?.Stop();
        if (!_loaded) return;
        try
        {
            Directory.CreateDirectory(ConfigService.LocalDataDir);
            File.WriteAllText(CachePath + ".tmp", JsonSerializer.Serialize(_cache));
            File.Move(CachePath + ".tmp", CachePath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

#if DEBUG
    /// <summary>Capture and self-test: made-up figures instead of real ones.</summary>
    internal static void SetForTest(string key, string json, DateTime? at = null)
    {
        Load();
        _cache[key] = new Entry { At = at ?? DateTime.Now, Data = JsonNode.Parse(json) };
        Tried[key] = DateTime.Now.AddHours(1);
        Changed?.Invoke(key);
    }
#endif
}
