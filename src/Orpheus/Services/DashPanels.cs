using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Orpheus.Models;
using Orpheus.Widgets;

namespace Orpheus.Services;

/// <summary>
/// The dashboard's panels and their options. Every kind of panel has one with the same id as its type ("market"); more of
/// the same kind get their own id ("market3f9a") and are kept in <see cref="DashSettings.Panels"/>. The page draws the
/// right-click menus; every value it sends back is checked here before it's kept.
/// </summary>
public static partial class DashPanels
{
    public static readonly string[] Types =
    {
        "hero", "focus", "weather", "market", "fx", "night", "money", "pc", "todo", "fares", "habits", "claude", "time", "net", "local", "budgets", "ahead",
        "clock", "apps", "search", "calendar", "sun", "air", "security", "modules", "ports", "lights", "notes", "countdown", "numbers", "prs",
    };

    /// <summary>Panels there's only ever one of: a second would show exactly the same thing.</summary>
    static readonly HashSet<string> Single = new() { "hero", "focus", "ahead", "night", "money", "pc", "todo", "fares", "habits", "claude", "net", "local", "budgets", "security", "modules", "ports", "lights", "prs" };

    /// <summary>Kinds that aren't on the dashboard until you add them. The page has the same list ("off" in dash.js and more.js).</summary>
    static readonly HashSet<string> Extras = new() { "budgets", "clock", "apps", "search", "calendar", "sun", "air", "security", "modules", "ports", "lights", "notes", "countdown", "numbers" };

    public const int MaxExtra = 40;

    /// <summary>The places a Home and away panel can show.</summary>
    internal static readonly (string Id, string City, string Tz)[] Cities =
    {
        ("nz", "Auckland", "New Zealand Standard Time"), ("uk", "London", "GMT Standard Time"),
        ("syd", "Sydney", "AUS Eastern Standard Time"), ("ny", "New York", "Eastern Standard Time"),
        ("la", "Los Angeles", "Pacific Standard Time"), ("par", "Paris", "Romance Standard Time"),
        ("dxb", "Dubai", "Arabian Standard Time"), ("sgp", "Singapore", "Singapore Standard Time"),
        ("tyo", "Tokyo", "Tokyo Standard Time"), ("chc", "Christchurch", "New Zealand Standard Time"),
    };

    /// <summary>The search engines a Web search panel can use.</summary>
    internal static readonly (string Key, string Name, string Url)[] Engines =
    {
        ("google", "Google", "https://www.google.com/search?q="),
        ("bing", "Bing", "https://www.bing.com/search?q="),
        ("ddg", "DuckDuckGo", "https://duckduckgo.com/?q="),
        ("youtube", "YouTube", "https://www.youtube.com/results?search_query="),
    };

    static DashSettings Settings => ConfigService.Current.Dash;

    [GeneratedRegex("^[a-z]{2,10}[a-z0-9]{0,10}$")] private static partial Regex IdRx();
    [GeneratedRegex(@"^[A-Za-z0-9.^=\-]{1,16}$")] private static partial Regex SymbolRx();
    [GeneratedRegex("^[A-Z]{6}(,[A-Z]{6}){0,2}$")] private static partial Regex PairsRx();

    public static bool IsSymbol(string s) => SymbolRx().IsMatch(s);

    static bool OneOf(string v, params string[] of) => of.Contains(v);
    static bool Text(string v, int max) => v.Length <= max && !v.Any(char.IsControl);

    /// <summary>What each option may hold. Anything not listed is refused.</summary>
    static readonly Dictionary<string, Func<string, bool>> Rules = new()
    {
        ["label"] = v => Text(v, 40),
        ["size"] = v => OneOf(v, "s", "m", "l", "f"),
        ["tall"] = v => OneOf(v, "0", "1"),
        ["symbol"] = IsSymbol,
        ["name"] = v => Text(v, 60),
        ["mp"] = DashData.IsPeriod,
        ["fp"] = DashData.IsPeriod,
        ["pairs"] = v => PairsRx().IsMatch(v),
        ["conv"] = v => OneOf(v, "0", "1"),
        ["amount"] = v => v.Length <= 14 && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _),
        ["a"] = v => Cities.Any(c => c.Id == v),
        ["b"] = v => Cities.Any(c => c.Id == v),
        ["source"] = v => OneOf(v, "favourites", "recent", "most"),
        ["engine"] = v => Engines.Any(e => e.Key == v),
        ["title"] = v => Text(v, 80),
        ["date"] = v => DateTime.TryParseExact(v, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        ["items"] = v => v.Split(',') is { Length: <= 6 } a && a.All(IsSymbol),
        ["system"] = v => OneOf(v, "0", "1"),
        ["by"] = v => OneOf(v, "cpu", "mem"),
        ["facts"] = v => OneOf(v, "0", "1"),
        ["secs"] = v => OneOf(v, "0", "1"),
        ["h12"] = v => OneOf(v, "0", "1"),
        ["hidedone"] = v => OneOf(v, "0", "1"),
        ["show"] = v => OneOf(v, "0", "1"), // added by hand, so it says why when it has nothing
    };

    /// <summary>Options about the panel itself, not what's in it: never shared.</summary>
    static readonly HashSet<string> OwnKeys = new() { "label", "size", "tall" };

    public static string? TypeOf(string id) => Types.Contains(id) ? id : Settings.Panels.FirstOrDefault(p => p.Id == id)?.Type;

    public static IEnumerable<string> Ids => Types.Concat(Settings.Panels.Select(p => p.Id).Where(i => !Types.Contains(i)));

    static WidgetConfig? Own(string id) => Settings.Panels.FirstOrDefault(p => p.Id == id);

    static WidgetConfig MakeOwn(string id)
    {
        if (Own(id) is { } o) return o;
        var made = new WidgetConfig { Id = id, Type = TypeOf(id) ?? id };
        Settings.Panels.Add(made);
        return made;
    }

    /// <summary>The first note and countdown use the ones from the old Widgets page, so there aren't two copies of your text.</summary>
    static bool Shared(string id, string key) => id is "notes" or "countdown" && !OwnKeys.Contains(key);

    public static string Get(string id, string key, string fallback = "")
    {
        var s = Shared(id, key) ? Store(id).Settings : Own(id)?.Settings;
        return s != null && s.TryGetValue(key, out var v) && v.Length > 0 ? v : fallback;
    }

    /// <summary>Keeps one option (empty = back to the default). False if the page sent something that isn't allowed.</summary>
    public static bool Set(string id, string key, string value)
    {
        if (TypeOf(id) == null || !Rules.TryGetValue(key, out var ok) || (value.Length > 0 && !ok(value))) return false;
        Write(id, key, value);
        return true;
    }

    static void Write(string id, string key, string value)
    {
        var s = Shared(id, key) ? Store(id).Settings : MakeOwn(id).Settings;
        if (value.Length == 0) s.Remove(key); else s[key] = value;
        if (key is "size" or "tall")
        {
            foreach (var r in Settings.Spots.Values.Select(t => t.GetValueOrDefault(id)).OfType<int[]>()) r[key == "size" ? 2 : 3] = 0;
            Settings.Moves++;
        }
        ConfigService.SaveSoon();
    }

    public static readonly string[] Tiers = { "x", "m", "s" };

    static bool SpotOk(string id, int[]? r) => IdRx().IsMatch(id) && r is { Length: 4 } && r[0] is >= -1 and < 24 && r[1] is >= -1 and < 1000 && r[2] is >= 0 and <= 24 && r[3] is >= 0 and <= 40;

    /// <summary>Keeps the arrangement the page sent. Anything that isn't a panel and four sensible numbers is left out.</summary>
    public static void SaveLayout(string side, List<string> order, List<string> hidden, JsonElement spots, bool auto, JsonElement hero = default, JsonElement placed = default)
    {
        On(side, () => (Order, Hidden) = (order, hidden));
        if (hero.ValueKind == JsonValueKind.Object) Settings.Hero = Heroes(hero, "m", "x");
        if (placed.ValueKind == JsonValueKind.Object) Settings.Placed = Heroes(placed, Tiers);
        if (spots.ValueKind == JsonValueKind.Object)
        {
            var all = new Dictionary<string, Dictionary<string, int[]>>();
            foreach (var t in spots.EnumerateObject().Where(t => Tiers.Contains(t.Name) && t.Value.ValueKind == JsonValueKind.Object))
            {
                var into = all[t.Name] = new();
                foreach (var p in t.Value.EnumerateObject().Take(100))
                {
                    if (p.Value.ValueKind != JsonValueKind.Array) continue;
                    var r = p.Value.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : -99).ToArray();
                    if (SpotOk(p.Name, r)) into[p.Name] = r;
                }
            }
            Settings.Spots = all;
        }
        if (!auto) Settings.Moves++;
        ConfigService.SaveSoon();
    }

    // ------------------------------------------------------------ the Swarm: how it's shown, and on which side

    /// <summary>The ways to show the Swarm, as Settings names them.</summary>
    public static readonly (string Key, string Label, string About)[] HeroStyles =
    {
        ("beside", "Card beside", "The Swarm in the open, what needs you next to it"),
        ("under", "Card under", "The Swarm in the open, what needs you below it"),
        ("classic", "One panel", "The original: the Swarm and a summary together"),
    };
    public static readonly (string Key, string Label)[] HeroSides = { ("left", "Left"), ("centre", "Centre"), ("right", "Right") };

    [GeneratedRegex("^(beside|under|classic):(left|centre|right|own)$")] private static partial Regex HeroRx();

    static Dictionary<string, string> Heroes(JsonElement e, params string[] keys) => e.EnumerateObject()
        .Where(p => keys.Contains(p.Name) && p.Value.ValueKind == JsonValueKind.String && HeroRx().IsMatch(p.Value.GetString()!))
        .ToDictionary(p => p.Name, p => p.Value.GetString()!);

    static (string Style, string Side) Split(string key) => (key.Split(':')[0], key.Split(':')[1]);
    static string UsualSide(string screen, string style) => style == "beside" ? "right" : "centre";

    /// <summary>What's chosen for a laptop ("m") or an ultrawide ("x"). The side is "own" once it's been dragged.</summary>
    public static (string Style, string Side) Hero(string screen) => Split(Settings.Hero.GetValueOrDefault(screen) ?? (screen == "x" ? "under:centre" : "beside:right"));

    /// <summary>Shows the Swarm another way. The page rearranges when it next lays that size of screen out.</summary>
    public static void SetHero(string screen, string style, string side)
    {
        var key = style + ":" + (side == "own" ? UsualSide(screen, style) : side);
        if (screen is not ("m" or "x") || !HeroRx().IsMatch(key)) return;
        Settings.Hero[screen] = key;
        On(screen, () => Hidden.Remove("hero") | (style != "classic" && Hidden.Remove("focus")));
        ConfigService.SaveSoon();
        Outside?.Invoke();
    }

    static Dictionary<string, Dictionary<string, Dictionary<string, int[]>>>? _plans;

    /// <summary>The starting arrangements the page uses, for the small pictures in Settings.</summary>
    public static Dictionary<string, int[]> Plan(string screen, string style, string side)
    {
        if (_plans == null)
        {
            using var r = new System.IO.StreamReader(typeof(DashPanels).Assembly.GetManifestResourceStream("dash/heroes.js")!);
            var js = r.ReadToEnd();
            _plans = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Dictionary<string, int[]>>>>(js[(js.IndexOf("PLANS =", StringComparison.Ordinal) + 7)..].Trim().TrimEnd(';'))!;
        }
        return _plans[screen][style + ":" + (side == "own" ? UsualSide(screen, style) : side)];
    }

    static Dictionary<string, Dictionary<string, int[]>> CopySpots() => Settings.Spots.ToDictionary(t => t.Key, t => t.Value.ToDictionary(p => p.Key, p => (int[])p.Value.Clone()));

    /// <summary>Forgets where a panel is, but not its size: the page puts it back in by its order.</summary>
    static void Unplace(string id)
    {
        foreach (var r in Settings.Spots.Values.Select(t => t.GetValueOrDefault(id)).OfType<int[]>()) r[0] = r[1] = -1;
        Settings.Moves++;
    }

    public const int MaxNote = 100_000;
    public static bool SetNote(string id, string text)
    {
        if (TypeOf(id) != "notes" || text.Length > MaxNote) return false;
        Write(id, "text", text);
        return true;
    }

    public static bool Add(string id, string type)
    {
        if (!Types.Contains(type) || Single.Contains(type) || !IdRx().IsMatch(id) || !id.StartsWith(type, StringComparison.Ordinal) ||
            TypeOf(id) != null || Settings.Panels.Count(p => !Types.Contains(p.Id)) >= MaxExtra) return false;
        Settings.Panels.Add(new WidgetConfig { Id = id, Type = type });
        NotElsewhere(id);
        ConfigService.SaveSoon();
        return true;
    }

    /// <summary>Removes an extra panel and its options, or only hides it here while the other size of screen shows it. The built-in ones are only ever hidden.</summary>
    public static void Remove(string id)
    {
        if (Types.Contains(id)) return;
        if (Elsewhere is { } there && TypeOf(id) != null && !there.Contains(id))
        {
            if (!Hidden.Contains(id)) Hidden.Add(id);
            Settings.Moves++;
            ConfigService.SaveSoon();
            return;
        }
        if (Settings.Panels.RemoveAll(p => p.Id == id) == 0) return;
        foreach (var l in new[] { Settings.Order, Settings.Hidden, Settings.WideOrder, Settings.WideHidden }) l?.Remove(id);
        foreach (var t in Settings.Spots.Values) t.Remove(id);
        Settings.Moves++;
        ConfigService.SaveSoon();
    }

    /// <summary>The settings a widget of this type keeps its data in: the first one from the old Widgets page, or one kept for the dashboard.</summary>
    public static WidgetConfig Store(string type)
    {
        if (ConfigService.Current.Widgets.FirstOrDefault(w => w.Type == type) is { } w) return w;
        if (Settings.Stores.FirstOrDefault(s => s.Type == type) is { } s) { s.Settings ??= new(); return s; }
        var made = new WidgetConfig { Type = type };
        Settings.Stores.Add(made);
        return made;
    }

    // ------------------------------------------------------------ what each panel shows

    public static string Symbol(string id) => Get(id, "symbol", id == "market" ? Settings.Market : DashData.Markets[0].Symbol);
    public static string MarketPeriod(string id) => Get(id, "mp", Settings.MarketPeriod);
    public static string FxPeriod(string id) => Get(id, "fp", Settings.FxPeriod);
    public static string[] Pairs(string id) => Get(id, "pairs", "GBPNZD,GBPUSD").Split(',');
    public static string[] Numbers(string id) => Get(id, "items", "GBPNZD=X,^GSPC,GC=F").Split(',');

    /// <summary>A place of the panel's own, else the one the dashboard uses.</summary>
    public static WidgetKit.Place? Location(string id) =>
        id != "weather" && Own(id) is { } o && WidgetKit.Read(o) is { } p ? p : DashData.Location();

    static bool OwnPlace(string id) => id != "weather" && Own(id) is { } o && WidgetKit.Read(o) != null;

    public static async Task<bool> PickLocation(System.Windows.Window? owner, string id)
    {
        if (id.Length == 0 || id == "weather" || TypeOf(id) is not ("weather" or "air" or "sun")) return await DashData.PickLocation(owner);
        if (!await WidgetKit.PickLocation(owner, MakeOwn(id))) return false;
        DashData.Refresh();
        return true;
    }

    static string At(string id) => Location(id) is { } p ? string.Create(CultureInfo.InvariantCulture, $"{p.Lat:0.00},{p.Lon:0.00}") : "";

    /// <summary>The data a panel reads, by its key in <see cref="DashData"/>.</summary>
    public static IEnumerable<string> Sources(string id) => TypeOf(id) switch
    {
        "weather" => At(id) is { Length: > 0 } at ? new[] { OwnPlace(id) ? "w:" + at : "weather" } : [],
        "air" => At(id) is { Length: > 0 } at ? new[] { "air:" + at } : [],
        "sun" => At(id) is { Length: > 0 } at ? new[] { "sun:" + at } : [],
        "market" => new[] { $"m:{Symbol(id)}:{MarketPeriod(id)}" },
        "fx" => Pairs(id).Select(p => $"m:{p}=X:{FxPeriod(id)}"),
        "numbers" => Numbers(id).Select(s => $"m:{s}:1M"),
        "ports" => new[] { "ports" },
        _ => [],
    };

    /// <summary>One panel for the page: its options (never keys or passwords: only what's in <see cref="Rules"/>) and where its data is.</summary>
    public static object Describe(string id)
    {
        var type = TypeOf(id)!;
        var s = Rules.Keys.Select(k => (k, v: Get(id, k))).Where(x => x.v.Length > 0).ToDictionary(x => x.k, x => x.v);
        switch (type)
        {
            case "market": s["symbol"] = Symbol(id); s["mp"] = MarketPeriod(id); break;
            case "fx": s["pairs"] = string.Join(",", Pairs(id)); s["fp"] = FxPeriod(id); break;
            case "numbers": s["items"] = string.Join(",", Numbers(id)); break;
        }
        return new
        {
            id, type, s, src = Sources(id).ToArray(),
            place = type is "weather" or "air" or "sun" ? Location(id)?.Name : null,
            places = type == "time" ? Places(id) : null,
            text = type == "notes" ? Get(id, "text") : null,
        };
    }

    /// <summary>The two places in a Home and away panel (the old World time widget's until changed): their offsets from UTC now.</summary>
    public static List<object> Places(string id)
    {
        var w = ConfigService.Current.Widgets.FirstOrDefault(x => x.Type == "worldtime")?.Settings;
        var ids = new[] { Get(id, "a", w?.GetValueOrDefault("b") ?? "uk"), Get(id, "b", w?.GetValueOrDefault("a") ?? "nz") };
        var utc = DateTime.UtcNow;
        return ids.Select(i => Cities.FirstOrDefault(c => c.Id == i)).Where(c => c.Id != null).Select(c =>
        {
            TimeZoneInfo tz;
            try { tz = TimeZoneInfo.FindSystemTimeZoneById(c.Tz); } catch (TimeZoneNotFoundException) { tz = TimeZoneInfo.Local; }
            return (object)new { id = c.Id, city = c.City, offset = tz.GetUtcOffset(utc).TotalMinutes };
        }).ToList();
    }

    // ------------------------------------------------------------ changed from outside the page (Claude's tools, undo)

    /// <summary>Panels, to-dos or notes text were changed somewhere other than the dashboard page.</summary>
    public static event Action? Outside;

    public static bool OnlyOne(string type) => Single.Contains(type);
    public static bool Shown(string id) => TypeOf(id) != null && !Hidden.Contains(id) && (!Extras.Contains(id) || Order.Contains(id));

    /// <summary>Every panel's place, including built-in ones that were never moved (as the page works it out).</summary>
    public static List<string> FullOrder()
    {
        var o = Order.Where(i => TypeOf(i) != null).Distinct().ToList();
        o.AddRange(Ids.Where(i => !o.Contains(i) && !Extras.Contains(i)).ToList());
        return o;
    }

    /// <summary>A panel as it is now, for undoing: null if there's no such panel.</summary>
    public static JsonNode? Capture(string id)
    {
        if (TypeOf(id) is not { } type) return null;
        var order = FullOrder();
        int at = order.IndexOf(id);
        return new JsonObject
        {
            ["side"] = Side, ["type"] = type, ["shown"] = Shown(id), ["next"] = at >= 0 && at + 1 < order.Count ? order[at + 1] : null, ["last"] = at >= 0 && at + 1 == order.Count,
            ["own"] = JsonSerializer.SerializeToNode(Own(id)?.Settings ?? new()),
            ["shared"] = JsonSerializer.SerializeToNode(id is "notes" or "countdown" ? Store(id).Settings : new()),
            ["text"] = Text(id),
            ["spots"] = JsonSerializer.SerializeToNode(CopySpots()), ["moves"] = Settings.Moves,
        };
    }

    public static string? Text(string id) => TypeOf(id) == "notes" ? Get(id, "text") : null;

    /// <summary>Takes a panel from one captured state to another, touching only what differs between them.</summary>
    public static void Put(string id, JsonNode? from, JsonNode? to) => On((string?)(to ?? from)?["side"] ?? Side, () => { PutHere(id, from, to); return true; });

    static void PutHere(string id, JsonNode? from, JsonNode? to)
    {
        // Nothing has been moved since the change: every panel goes back exactly where it was.
        var spots = from?["moves"] is { } m && (int)m == Settings.Moves && to?["spots"] is { } sp ? sp.Deserialize<Dictionary<string, Dictionary<string, int[]>>>() : null;
        if (to == null) { Remove(id); Outside?.Invoke(); return; }
        if (TypeOf(id) == null && (string?)to["type"] is { } type && Types.Contains(type)) { Settings.Panels.Add(new WidgetConfig { Id = id, Type = type }); NotElsewhere(id); }
        void Each(string part, Func<Dictionary<string, string>> where)
        {
            var a = from?[part] as JsonObject ?? new();
            var b = to[part] as JsonObject ?? new();
            foreach (var k in a.Select(x => x.Key).Union(b.Select(x => x.Key)).ToList())
            {
                string? was = (string?)a[k], want = (string?)b[k];
                if (was == want) continue;
                if (want == null) where().Remove(k); else where()[k] = want;
            }
        }
        Each("own", () => MakeOwn(id).Settings);
        if (id is "notes" or "countdown") Each("shared", () => Store(id).Settings);
        if (from == null || (bool)from["shown"]! != (bool)to["shown"]! || (string?)from["next"] != (string?)to["next"])
        {
            var o = FullOrder();
            o.Remove(id);
            int at = (string?)to["next"] is { } next ? o.IndexOf(next) : -1;
            if ((bool)to["shown"]! || !Extras.Contains(id)) o.Insert(at < 0 ? o.Count : at, id);
            Order = o;
            Hidden.Remove(id);
            if (!(bool)to["shown"]! && !Extras.Contains(id)) Hidden.Add(id);
            Unplace(id);
        }
        if (spots != null) (Settings.Spots, Settings.Moves) = (spots, (int)to["moves"]!);
        Clean(Settings);
        ConfigService.Save();
        Outside?.Invoke();
    }

    /// <summary>Shows a panel at a place among those shown (from 1; 0 = where it was, or last), or hides it.</summary>
    public static void Place(string id, bool show, int place = 0)
    {
        var o = FullOrder();
        Hidden.Remove(id);
        if (!show) { if (Extras.Contains(id)) o.Remove(id); else Hidden.Add(id); }
        else if (place > 0)
        {
            o.Remove(id);
            var before = o.Where(i => !Hidden.Contains(i)).ElementAtOrDefault(place - 1);
            o.Insert(before == null ? o.Count : o.IndexOf(before), id);
        }
        else if (!o.Contains(id)) o.Add(id);
        if (place > 0) Unplace(id); else Settings.Moves++;
        Order = o;
        ConfigService.Save();
        Outside?.Invoke();
    }

    /// <summary>A new id for another panel of a kind.</summary>
    public static string NewId(string type)
    {
        for (; ; )
        {
            var id = type + Guid.NewGuid().ToString("N")[..4];
            if (TypeOf(id) == null) return id;
        }
    }

    public static void Told() => Outside?.Invoke();

    /// <summary>The to-do list the dashboard and Claude's tools share.</summary>
    public static List<TodoItem> Todos()
    {
        try { return JsonSerializer.Deserialize<List<TodoItem>>(Store("todo").Settings.GetValueOrDefault("items", "[]")) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public static void SaveTodos(List<TodoItem> items)
    {
        Store("todo").Settings["items"] = JsonSerializer.Serialize(items);
        ConfigService.Save();
        Outside?.Invoke();
    }

    /// <summary>A restored or hand-edited config: drop panels and options that aren't allowed.</summary>
    public static void Clean(DashSettings d)
    {
        d.Panels = CleanPanels(d.Panels);
        (d.Hero, d.Placed, d.Spots) = (CleanHeroes(d.Hero, "m", "x"), CleanHeroes(d.Placed, Tiers), CleanSpots(d.Spots));
        if (d.WideOrder == null || d.WideHidden == null) d.WideOrder = d.WideHidden = null;
        d.WideOrder?.RemoveAll(i => i == null);
        d.WideHidden?.RemoveAll(i => i == null);
        d.Layouts ??= new();
        d.Layouts.RemoveAll(l => l?.Id == null || LayoutName(l.Name ?? "").Length == 0);
        foreach (var l in d.Layouts)
        {
            l.Name = LayoutName(l.Name);
            (l.Order, l.Hidden) = ((l.Order ?? new()).Where(i => i != null).ToList(), (l.Hidden ?? new()).Where(i => i != null).ToList());
            (l.Hero, l.Placed, l.Spots, l.Panels) = (CleanHeroes(l.Hero, "m", "x"), CleanHeroes(l.Placed, Tiers), CleanSpots(l.Spots), CleanPanels(l.Panels));
        }
    }

    static Dictionary<string, string> CleanHeroes(Dictionary<string, string>? d, params string[] keys) =>
        (d ?? new()).Where(h => keys.Contains(h.Key) && h.Value != null && HeroRx().IsMatch(h.Value)).ToDictionary(h => h.Key, h => h.Value);

    static Dictionary<string, Dictionary<string, int[]>> CleanSpots(Dictionary<string, Dictionary<string, int[]>>? d) =>
        (d ?? new()).Where(t => Tiers.Contains(t.Key) && t.Value != null).ToDictionary(t => t.Key, t => t.Value.Where(p => SpotOk(p.Key, p.Value)).ToDictionary(p => p.Key, p => p.Value));

    static List<WidgetConfig> CleanPanels(List<WidgetConfig>? panels)
    {
        var ok = (panels ?? new()).Where(p => p?.Id != null && Types.Contains(p.Type) && (p.Id == p.Type || (IdRx().IsMatch(p.Id) && !Types.Contains(p.Id)))).DistinctBy(p => p.Id).ToList();
        foreach (var p in ok)
        {
            p.Settings ??= new();
            foreach (var (k, v) in p.Settings.ToList())
                if (v == null || (Rules.TryGetValue(k, out var may) && v.Length > 0 && !may(v))) p.Settings.Remove(k);
        }
        return ok;
    }
}
