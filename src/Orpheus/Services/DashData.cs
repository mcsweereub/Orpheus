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
/// panels fill at once next time, and still show something offline. Module data is only read while that module is running, on
/// whichever page you are: nothing here starts one, and a stopped module's panel shows its last figures with their age. Everything runs on the UI thread; only the waiting is async.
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
        ("nightstate", "nightshift", "/api/state", n => Pick(n, "counts", "usage", "accounts", "caps", "settings", "totals")),
        ("money", "finigan", "/api/overview", n => Pick(n, "empty", "month", "day", "days_in_month", "last_date", "days_old", "is_current", "kpis", "pace", "budgets", "left_to_spend", "per_day")),
        ("habits", "momentum", "/api/habits", n => Pick(n, "habits")),
        ("habitsToday", "momentum", "/api/today", n => Pick(n, "due", "done")),
        ("deals", "dealer", "/api/deals?show=rated&sort=score", n => n["deals"] is JsonArray a ? new JsonArray(a.Take(6).Select(d => Pick(d!, "destination", "destination_name", "origin_airport", "price", "currency", "baseline", "discount", "grade", "depart_date", "return_date")).ToArray()) : null),
        ("cards", "scholar", "/api/today", n => Pick(n, "cards")),
        ("security", "guardian", "/api/status", Security),
    };

    static JsonNode? Pick(JsonNode n, params string[] keys)
    {
        if (n is not JsonObject o) return null;
        var r = new JsonObject();
        foreach (var k in keys) if (o[k] is { } v) r[k] = v.DeepClone();
        return r;
    }

    /// <summary>The markets offered straight away; any other Yahoo Finance symbol can be found from a Markets panel's menu.</summary>
    public static readonly (string Symbol, string Name)[] Markets =
    {
        ("^GSPC", "S&P 500"), ("^FTSE", "FTSE 100"), ("^IXIC", "Nasdaq"), ("GC=F", "Gold"), ("BTC-USD", "Bitcoin"),
    };
    static readonly Dictionary<string, (string Range, string Interval)> Periods = new()
    {
        ["1D"] = ("1d", "15m"), ["1W"] = ("5d", "60m"), ["1M"] = ("1mo", "1d"), ["3M"] = ("3mo", "1d"), ["1Y"] = ("1y", "1wk"), ["5Y"] = ("5y", "1mo"),
    };
    public static bool IsPeriod(string p) => Periods.ContainsKey(p);

    /// <summary>Fetches whatever is due. Called when a page opens and every few seconds while it's showing.</summary>
    public static void Refresh(bool now = false)
    {
        Load();
        if (Location() is { } home) _ = Fetch("weather", TimeSpan.FromMinutes(20), () => Weather(home, main: true), now);
        foreach (var id in Shown)
            foreach (var key in DashPanels.Sources(id)) _ = FetchFor(id, key, now);
        if (NightShiftCli.FindExe() != null) _ = Fetch("jobs", TimeSpan.FromSeconds(60), Jobs, now);
        if (!PullRequests.TestOff) _ = Fetch("prs", PrsEvery, PullRequests.Read, now); // "Needs you" uses them, shown or not
        FromModules(TimeSpan.FromMinutes(2), now);
    }

    /// <summary>Reads what the running modules have for the dashboard; one module's only, if it's named.</summary>
    static void FromModules(TimeSpan every, bool now = false, string? only = null)
    {
        foreach (var (key, module, path, trim) in ModuleSources)
            if ((only == null || module == only) && ModuleManager.Find(module) is { State: ModuleState.Running } host)
                _ = Fetch(key, every, async () => JsonNode.Parse(await ModuleApi.GetAsync(host, path)) is { } n ? trim(n) : null, now);
    }

    static readonly HashSet<ModuleHost> Watched = new();

    /// <summary>A module's figures are kept as soon as it has started, even if you open it on its own page and never see the dashboard.</summary>
    static void WatchModules()
    {
        foreach (var h in ModuleManager.All)
            if (Watched.Add(h))
                h.StateChanged += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => { if (h.State == ModuleState.Running) FromModules(TimeSpan.FromMinutes(2), now: true, only: h.Entry.Id); });
    }

    static readonly TimeSpan PrsEvery = TimeSpan.FromMinutes(10);

    /// <summary>The panels on screen, as the page last said: only their data is fetched.</summary>
    public static IReadOnlyList<string> Shown { get; set; } = [];

    /// <summary>What a panel shows comes from these.</summary>
    public static IEnumerable<string> KeysFor(string id) => DashPanels.TypeOf(id) switch
    {
        "local" => ["jobs", "localuse"],
        "night" or "claude" => ["nightstate", "jobs"],
        "money" or "budgets" => ["money"],
        "habits" => ["habits", "habitsToday"],
        "fares" => ["deals"],
        "security" => ["security"],
        "prs" => ["prs"],
        "pc" => ["pc"],
        "focus" => ["nightstate", "jobs", "prs", "money", "cards", "habitsToday", "deals"],
        "ahead" => ["weather", "jobs"],
        _ => DashPanels.Sources(id),
    };

    /// <summary>Gets a panel's data if it's due, and waits for it (Claude can ask about panels that aren't on screen).</summary>
    public static async Task Need(string id)
    {
        Load();
        var keys = KeysFor(id).ToList();
        var asked = new List<Task>();
        if (keys.Contains("weather") && Location() is { } home) asked.Add(Fetch("weather", TimeSpan.FromMinutes(20), () => Weather(home, main: true), false));
        foreach (var k in DashPanels.Sources(id)) asked.Add(FetchFor(id, k, false));
        if (keys.Contains("jobs") && NightShiftCli.FindExe() != null) asked.Add(Fetch("jobs", TimeSpan.FromSeconds(60), Jobs, false));
        if (keys.Contains("prs") && !PullRequests.TestOff) asked.Add(Fetch("prs", PrsEvery, PullRequests.Read, false));
        foreach (var (key, module, path, trim) in ModuleSources)
            if (keys.Contains(key) && ModuleManager.Find(module) is { State: ModuleState.Running } host)
                asked.Add(Fetch(key, TimeSpan.FromMinutes(2), async () => JsonNode.Parse(await ModuleApi.GetAsync(host, path)) is { } n ? trim(n) : null, false));
        await Task.WhenAny(Task.WhenAll(asked), Task.Delay(TimeSpan.FromSeconds(20)));
    }

    static Task FetchFor(string id, string key, bool now)
    {
        if (key.StartsWith("m:"))
        {
            int cut = key.LastIndexOf(':');
            string symbol = key[2..cut], period = key[(cut + 1)..];
            return Fetch(key, TimeSpan.FromMinutes(period == "1D" ? 3 : 15), () => Yahoo(symbol, period), now);
        }
        if (key == "ports") return Fetch(key, TimeSpan.FromSeconds(15), () => PortsWidget.Snapshot(DashPanels.Get("ports", "system") == "1"), now);
        if (DashPanels.Location(id) is { } p)
        {
            if (key.StartsWith("w:")) return Fetch(key, TimeSpan.FromMinutes(20), () => Weather(p, main: false), now);
            if (key.StartsWith("air:")) return Fetch(key, TimeSpan.FromMinutes(45), () => AirQualityWidget.Read(p), now);
            if (key.StartsWith("sun:")) return Fetch(key, TimeSpan.FromMinutes(30), () => Task.FromResult<JsonNode?>(SunWidget.Read(p)), now);
        }
        return Task.CompletedTask;
    }

    /// <summary>Looks a company, fund, index or currency up by name (Yahoo Finance), for "Find another" in a Markets panel's menu.</summary>
    public static async Task<List<object>?> FindSymbols(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(await WidgetKit.Web.GetStringAsync($"https://query1.finance.yahoo.com/v1/finance/search?quotesCount=8&newsCount=0&q={Uri.EscapeDataString(text)}"));
            static string S(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            return doc.RootElement.GetProperty("quotes").EnumerateArray()
                .Select(q => (Symbol: S(q, "symbol"), Name: S(q, "shortname") is { Length: > 0 } n ? n : S(q, "longname"), Where: S(q, "exchDisp"), Kind: S(q, "typeDisp")))
                .Where(q => DashPanels.IsSymbol(q.Symbol)).Select(q => (object)new { symbol = q.Symbol, name = q.Name.Length > 0 ? q.Name : q.Symbol, where = q.Where, kind = q.Kind }).ToList();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }

    /// <summary>Guardian's findings, worst first, in the words the Security widget uses.</summary>
    static JsonNode? Security(JsonNode n)
    {
        int I(string part, string name) => (int?)(double?)(n[part] as JsonObject)?[name] ?? 0;
        var lines = new List<(string Level, string Text)>();
        void Add(string level, int count, string one, string many) { if (count > 0) lines.Add((level, $"{count} {(count == 1 ? one : many)}")); }
        Add("bad", I("files", "danger"), "dangerous download", "dangerous downloads");
        Add("warn", I("files", "caution"), "download to check", "downloads to check");
        Add("warn", I("startup", "new"), "new startup item", "new startup items");
        Add("warn", I("code", "high"), "high-risk code finding", "high-risk code findings");
        if (n["security"]?["items"] is JsonArray items)
            foreach (var i in items)
                if ((string?)i?["level"] is "bad" or "warn") lines.Add(((string)i!["level"]!, $"{i["title"]}: {i["detail"]}"));
        return new JsonObject
        {
            ["level"] = (string?)n["summary"]?["level"] ?? "unknown",
            ["lines"] = new JsonArray(lines.OrderBy(l => l.Level == "bad" ? 0 : 1).Take(12).Select(l => (JsonNode)new JsonObject { ["level"] = l.Level, ["text"] = l.Text }).ToArray()),
        };
    }

    static async Task Fetch(string key, TimeSpan every, Func<Task<JsonNode?>> get, bool now)
    {
        // A failed try waits its turn too (half a minute at most), so a broken source isn't hammered.
        var wait = Errors.ContainsKey(key) ? TimeSpan.FromSeconds(Math.Min(30, every.TotalSeconds)) : every;
        if (Busy.Contains(key) || (Tried.TryGetValue(key, out var t) && DateTime.Now - t < (now ? TimeSpan.FromSeconds(5) : wait))) return;
        Busy.Add(key);
        Tried[key] = DateTime.Now;
        try
        {
            if (await get() is { } data) { _cache[key] = new Entry { At = DateTime.Now, Data = data }; Errors.Remove(key); }
            else if (_cache.ContainsKey(key)) Errors.Remove(key);
            else throw new KeyNotFoundException(); // an answer with nothing in it: say so, or the panel would look like it's loading for ever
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

    static async Task<JsonNode?> Weather(WidgetKit.Place p, bool main)
    {
        string N(double v) => v.ToString(CultureInfo.InvariantCulture);
        var n = JsonNode.Parse(await WidgetKit.Web.GetStringAsync(
            $"https://api.open-meteo.com/v1/forecast?latitude={N(p.Lat)}&longitude={N(p.Lon)}&current=temperature_2m,apparent_temperature,weather_code,wind_speed_10m,is_day" +
            "&hourly=temperature_2m,precipitation_probability&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&timezone=auto&forecast_days=7"));
        if (n?["current"] is not JsonObject cur) return null;
        if (main) Controls.Backgrounds.WeatherNow.Set(cur["weather_code"]!.GetValue<int>(), cur["is_day"]?.GetValue<int>() != 0, cur["wind_speed_10m"]!.GetValue<double>());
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
        ModuleManager.ModulesChanged += WatchModules;
        WatchModules();
        _pc = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; // the first reading comes quickly
        _pc.Tick += (_, _) => { _pc.Interval = TimeSpan.FromMinutes(1); Sample(); FromModules(TimeSpan.FromMinutes(5)); };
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
        if (key == "localuse") return new { data = LocalUse.Days(), at = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), error = (string?)null };
        Load();
        var e = _cache.GetValueOrDefault(key);
        return new { data = e?.Data, at = e == null ? 0 : new DateTimeOffset(e.At).ToUnixTimeMilliseconds(), error = Errors.GetValueOrDefault(key) };
    }

    /// <summary>Sources whose last try failed and that aren't being tried now.</summary>
    public static List<string> FailedAndIdle() => Errors.Keys.Where(k => !Busy.Contains(k)).ToList();

    /// <summary>The last answer from a source, for checking what the page asks to open.</summary>
    public static JsonNode? Cached(string key)
    {
        Load();
        return _cache.GetValueOrDefault(key)?.Data;
    }

    /// <summary>Everything the page can use now (market history only for the periods it's showing).</summary>
    public static IEnumerable<string> Keys()
    {
        yield return "weather";
        yield return "jobs";
        yield return "prs";
        yield return "localuse";
        yield return "pc";
        foreach (var k in Shown.SelectMany(DashPanels.Sources).Distinct()) if (k != "weather") yield return k;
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
            // Markets and places looked at once don't stay for ever. What's on the dashboard does, however long ago Orpheus was last open.
            var keep = Shown.SelectMany(DashPanels.Sources).ToHashSet();
            foreach (var k in _cache.Where(e => Shown.Count > 0 && !keep.Contains(e.Key) && e.Key.Contains(':') && DateTime.Now - e.Value.At > TimeSpan.FromDays(14)).Select(e => e.Key).ToList()) _cache.Remove(k);
            Directory.CreateDirectory(ConfigService.LocalDataDir);
            File.WriteAllText(CachePath + ".tmp", JsonSerializer.Serialize(_cache));
            File.Move(CachePath + ".tmp", CachePath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

#if DEBUG
    /// <summary>As if Orpheus had been closed and opened: only what was saved is left.</summary>
    internal static void ReopenForTest() { Save(); _cache = new(); Errors.Clear(); _loaded = false; }

    internal static void SetErrorForTest(string key, string error) { Errors[key] = error; Changed?.Invoke(key); }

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
