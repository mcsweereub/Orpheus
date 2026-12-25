using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Orpheus.Helpers;
using Orpheus.Interop;
using Orpheus.Modules;
using Orpheus.Services;

namespace Orpheus.Widgets;

// The dashboard's full-width bands (docs/mockups/dashboard-instrument.dc.html): a header with the date and a
// big clock, one hero panel, a joined strip of key numbers and a row of module chips. They are widgets like
// any other (add, remove, reorder), but span the whole width at their own height and aren't scaled.

/// <summary>Shared look for the bands.</summary>
static class Band
{
    /// <summary>Plain text that wraps instead of being cut off.</summary>
    public static TextBlock Wrap(string text, double size, string brush = "TextBrush", FontWeight? weight = null)
    {
        var t = Ui.Text(text, size, brush, weight);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    /// <summary>A big number with a fixed line height (so 72px digits don't carry 96px of leading).</summary>
    public static TextBlock Big(string text, double size, double lineHeight)
    {
        var t = WidgetKit.Num(text, size);
        t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        t.LineHeight = lineHeight;
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    public static Ellipse Dot(string brush, double size)
    {
        var e = new Ellipse { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center };
        e.SetResourceReference(Shape.FillProperty, brush);
        return e;
    }

    /// <summary>A thin bar: track plus fill (0..1), with an optional marker (0..1) for a limit.</summary>
    public static FrameworkElement Bar(double value, double height, string fill = "TextBrush", double? marker = null)
    {
        var g = new Grid { Height = height + 8, ClipToBounds = false };
        var track = new Border { Height = height, CornerRadius = new CornerRadius(height / 2), VerticalAlignment = VerticalAlignment.Center };
        track.SetResourceReference(Border.BackgroundProperty, "TrackBrush");
        g.Children.Add(track);
        var fillGrid = new Grid();
        fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Clamp(value, 0, 1), GridUnitType.Star) });
        fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - Math.Clamp(value, 0, 1), GridUnitType.Star) });
        var f = new Border { Height = height, CornerRadius = new CornerRadius(height / 2), VerticalAlignment = VerticalAlignment.Center };
        f.SetResourceReference(Border.BackgroundProperty, fill);
        fillGrid.Children.Add(f);
        g.Children.Add(fillGrid);
        if (marker is { } m && m > 0 && m < 1)
        {
            var mg = new Grid();
            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(m, GridUnitType.Star) });
            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            mg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - m, GridUnitType.Star) });
            var tick = new Border { Width = 2, Height = height + 8, Margin = new Thickness(-1, 0, -1, 0) };
            tick.SetResourceReference(Border.BackgroundProperty, "WarningBrush");
            Grid.SetColumn(tick, 1);
            mg.Children.Add(tick);
            g.Children.Add(mg);
        }
        return g;
    }

    /// <summary>A labelled usage bar: "5-hour ........ 64%", the bar, and a note under it.</summary>
    public static FrameworkElement Usage(string label, double fraction, string note, double? marker = null)
    {
        var sp = new StackPanel();
        var top = new DockPanel();
        var pct = WidgetKit.Num($"{fraction * 100:0}%", 13);
        DockPanel.SetDock(pct, Dock.Right);
        top.Children.Add(pct);
        top.Children.Add(Ui.Text(label, 13, "SubTextBrush"));
        sp.Children.Add(top);
        var bar = Bar(fraction, 6, "TextBrush", marker);
        bar.Margin = new Thickness(0, 4, 0, 0);
        sp.Children.Add(bar);
        var n = Wrap(note, 12, "FaintBrush");
        n.Margin = new Thickness(0, 2, 0, 0);
        sp.Children.Add(n);
        return sp;
    }
}

/// <summary>Date, greeting and a big clock on the left; other places' times on the right. No panel.</summary>
public class HeaderBand : WidgetBase
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    string _shown = "";

    public override bool FullWidth => true;
    public override bool Frameless => true;
    public override bool ShowTitle => false;

    bool H24 => GetBool("h24", true);
    string[] Places => Get("places", "uk,nz").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public override void Initialize()
    {
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

    void Tick()
    {
        var now = DateTime.Now;
        var key = now.ToString("yyyyMMddHHmm") + H24 + Get("places") + ConfigService.Current.DisplayName;
        if (key == _shown) return; // redraw once a minute, not every second
        _shown = key;
        Render(now);
    }

    void Render(DateTime now)
    {
        var root = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 40, 0) };

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(24, 0, 0, 4) };
        foreach (var id in Places.Take(3))
        {
            var c = WorldTimeWidget.Cities.FirstOrDefault(x => x.Id == id);
            if (c.Id == null) continue;
            TimeZoneInfo tz;
            try { tz = TimeZoneInfo.FindSystemTimeZoneById(c.Tz); } catch (TimeZoneNotFoundException) { continue; }
            var t = TimeZoneInfo.ConvertTime(now, tz);
            var place = new StackPanel { Margin = new Thickness(right.Children.Count == 0 ? 0 : 40, 0, 0, 0) };
            place.Children.Add(Ui.Label(c.City));
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            line.Children.Add(WidgetKit.Num(t.ToString(H24 ? "HH:mm" : "h:mm", CultureInfo.InvariantCulture), 24));
            var day = Ui.Text(t.Date == now.Date ? (H24 ? "today" : t.ToString("tt", CultureInfo.InvariantCulture)) : t.ToString("ddd", CultureInfo.InvariantCulture), 14, "SubTextBrush");
            day.Margin = new Thickness(8, 0, 0, 3);
            day.VerticalAlignment = VerticalAlignment.Bottom;
            line.Children.Add(day);
            place.Children.Add(line);
            right.Children.Add(place);
        }
        DockPanel.SetDock(right, Dock.Right);
        root.Children.Add(right);

        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom };
        var name = ConfigService.Current.DisplayName;
        left.Children.Add(Band.Wrap($"{now:dddd d MMMM} · {Ui.Greeting(now)}{(string.IsNullOrWhiteSpace(name) ? "" : ", " + name)}", 14, "SubTextBrush"));
        var clock = Band.Big(now.ToString(H24 ? "HH:mm" : "h:mm", CultureInfo.InvariantCulture), 72, 76);
        clock.Margin = new Thickness(-4, 8, 0, 0); // optical: the mono digits carry side bearing
        if (!H24)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(clock);
            var ampm = Ui.Text(now.ToString("tt", CultureInfo.InvariantCulture), 20, "SubTextBrush");
            ampm.VerticalAlignment = VerticalAlignment.Bottom;
            ampm.Margin = new Thickness(8, 0, 0, 10);
            row.Children.Add(ampm);
            left.Children.Add(row);
        }
        else left.Children.Add(clock);
        System.Windows.Automation.AutomationProperties.SetName(clock, "Time " + now.ToString("t"));
        root.Children.Add(left);
        Content = root;
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("24-hour time", () => { SetBool("h24", !H24); Tick(); }, H24);
        var places = Places.ToList();
        foreach (var c in WorldTimeWidget.Cities)
        {
            var id = c.Id;
            yield return Ui.Item("Show " + c.City, () =>
            {
                var list = Places.ToList();
                if (!list.Remove(id)) list.Add(id);
                Set("places", string.Join(",", list.Take(3)));
                Tick();
            }, places.Contains(id));
        }
    }

    public override void Dispose() => _timer.Stop();
}

/// <summary>
/// The one hero panel: what Night Shift is working on, with the usage bars, read from the Night Shift module's own
/// API. Without the Night Shift module it hides itself, so the next band (the key numbers) becomes the top panel.
/// </summary>
public class NightShiftHero : WidgetBase
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(30) };
    ModuleHost? _host;
    JsonDocument? _state, _jobs;
    string? _error;

    public override bool FullWidth => true;
    public override bool ShowTitle => false;

#if DEBUG
    /// <summary>Capture tool: show this sample instead of asking the module (which may not be installed).</summary>
    internal static (string State, string Jobs)? TestData;
#endif

    public override void Initialize()
    {
        ModuleManager.ModulesChanged += Hook;
        _timer.Tick += (_, _) => _ = RefreshAsync();
        _timer.Start();
        Hook();
    }

    void Hook()
    {
        if (_host != null) _host.StateChanged -= OnState;
        _host = ModuleManager.Find("nightshift");
        if (_host != null) _host.StateChanged += OnState;
        _ = RefreshAsync();
    }

    void OnState() => Dispatcher.BeginInvoke(() => _ = RefreshAsync());

    async Task RefreshAsync()
    {
#if DEBUG
        if (TestData is { } td)
        {
            _state = JsonDocument.Parse(td.State);
            _jobs = JsonDocument.Parse(td.Jobs);
            Render(true);
            return;
        }
#endif
        if (_host?.State == ModuleState.Running)
        {
            try
            {
                var s = await ModuleApi.GetAsync(_host, "/api/state");
                var j = await ModuleApi.GetAsync(_host, "/api/jobs");
                _state = JsonDocument.Parse(s);
                _jobs = JsonDocument.Parse(j);
                _error = null;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
            {
                _error = "Couldn't read Night Shift's status just now.";
            }
        }
        Render(_host?.State == ModuleState.Running);
    }

    static double Num(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static JsonElement Obj(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    static string When(double unix, string format) =>
        unix > 0 ? DateTimeOffset.FromUnixTimeSeconds((long)unix).ToLocalTime().ToString(format, CultureInfo.InvariantCulture) : "";

    void Render(bool running)
    {
#if DEBUG
        bool test = TestData != null;
#else
        bool test = false;
#endif
        if (_host == null && !test)
        {
            // No Night Shift: hand the top spot to the next band.
            Visibility = Visibility.Collapsed;
            Content = null;
            return;
        }
        Visibility = Visibility.Visible;

        var grid = new Grid { Margin = new Thickness(32, 28, 32, 28) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 200 });

        var main = new StackPanel { Margin = new Thickness(0, 0, 32, 0) };
        var actions = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        var open = new Button { Content = "Open Night Shift", Margin = new Thickness(0, 0, 12, 0) };
        open.Styled("AccentButton");
        open.Click += (_, _) => (Owner as MainWindow)?.Navigate("module:nightshift");

        if (!running && !test)
        {
            main.Children.Add(StatusLine("OffBrush", _host!.State == ModuleState.Starting ? "Night Shift · starting" : "Night Shift · stopped", false));
            main.Children.Add(Title("Night Shift isn't running"));
            main.Children.Add(Sub("Start it to see what it's working on and how much of your Claude allowance is left. Queued jobs run on their own either way."));
            var start = new Button { Content = "Start Night Shift", Margin = new Thickness(0, 0, 12, 0) };
            start.Styled("AccentButton");
            start.Click += async (_, _) => { if (_host != null) await ModuleManager.StartAsync(_host, Owner); };
            actions.Children.Add(start);
            main.Children.Add(actions);
            grid.Children.Add(main);
            Content = grid;
            return;
        }

        var state = _state?.RootElement ?? default;
        var counts = Obj(state, "counts");
        var job = _jobs?.RootElement is { ValueKind: JsonValueKind.Array } arr
            ? arr.EnumerateArray().FirstOrDefault(j => Str(j, "status") == "running")
            : default;
        int queued = (int)Num(counts, "queued"), toMerge = (int)Num(counts, "to_merge");
        bool working = job.ValueKind == JsonValueKind.Object;
        bool waiting = !working && _jobs?.RootElement is { ValueKind: JsonValueKind.Array } a2 && a2.EnumerateArray().Any(j => Str(j, "status") == "waiting_limit");
        string word = working ? "working" : waiting ? "waiting for your limits" : queued > 0 ? "queued" : "idle";
        main.Children.Add(StatusLine(working ? "AccentBrush" : "OffBrush", "Night Shift · " + word, working));

        if (working)
        {
            main.Children.Add(Title(Str(job, "title") ?? "A job"));
            double turns = Num(job, "turns"), budget = Num(Obj(job, "budget"), "turns");
            var parts = new List<string>();
            parts.Add(budget > 0 ? $"Step {turns:0} of about {budget:0}" : $"Step {turns:0}");
            if (Num(job, "started_at") is > 0 and var st) parts.Add("started " + When(st, "HH:mm"));
            if (queued > 0) parts.Add($"then {queued} more in the queue");
            main.Children.Add(Sub(string.Join(" · ", parts)));
            if (budget > 0)
            {
                var bar = Band.Bar(turns / budget, 4, "AccentBrush");
                bar.Margin = new Thickness(0, 8, 0, 0);
                main.Children.Add(bar);
            }
        }
        else
        {
            main.Children.Add(Title(queued > 0 ? $"{queued} job{(queued == 1 ? "" : "s")} in the queue" : "Nothing queued"));
            main.Children.Add(Sub(_error ?? (waiting ? "It carries on when your usage drops below the limits you set." : "Queue work in Night Shift and it runs while you're away.")));
        }
        // Orpheus Link: what Night Shift is doing on the other PC.
        if (Link.LinkService.Active)
            foreach (var o in Link.LinkService.Node.OtherJobs) main.Children.Add(Sub("On " + Views.Dialogs.LinkDialogs.JobsLine(o)));
        actions.Children.Add(open);
        if (toMerge > 0)
        {
            var merge = new Button { Content = $"{toMerge} to merge" };
            merge.Click += (_, _) => (Owner as MainWindow)?.Navigate("module:nightshift");
            actions.Children.Add(merge);
        }
        main.Children.Add(actions);
        grid.Children.Add(main);

        // Usage: the 5-hour and weekly windows, with the limits Night Shift keeps to.
        var usage = Obj(state, "usage");
        var settings = Obj(state, "settings");
        var side = new Border { BorderThickness = new Thickness(1, 0, 0, 0), Padding = new Thickness(32, 0, 0, 0) };
        side.SetResourceReference(Border.BorderBrushProperty, "TrackBrush");
        var bars = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        if (usage.ValueKind == JsonValueKind.Object)
        {
            double cap5 = Num(settings, "five_hour_cap");
            bool weekdays = settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("five_hour_cap_weekdays_only", out var wd) && wd.ValueKind == JsonValueKind.True;
            string note5 = cap5 is > 0 and < 100 ? $"{(weekdays ? "Weekday limit" : "Limit")} {cap5:0}%" : "No limit set";
            if (When(Num(usage, "five_hour_resets_at"), "HH:mm") is { Length: > 0 } r5) note5 += " · resets " + r5;
            bars.Children.Add(Band.Usage("5-hour", Num(usage, "five_hour"), note5, cap5 is > 0 and < 100 ? cap5 / 100 : null));
            double capWeek = Num(Obj(state, "caps"), "stop");
            var week = Band.Usage("Week", Num(usage, "seven_day"),
                (capWeek is > 0 and < 100 ? $"Night Shift stops at {capWeek:0}% · " : "") + "resets " + When(Num(usage, "seven_day_resets_at"), "ddd HH:mm"),
                capWeek is > 0 and < 100 ? capWeek / 100 : null);
            week.Margin = new Thickness(0, 20, 0, 0);
            bars.Children.Add(week);
        }
        else bars.Children.Add(Band.Wrap("Usage shows here once Night Shift has run a job.", 13, "SubTextBrush"));
        if (Spend(Obj(state, "totals")) is { } spend) bars.Children.Add(spend);
        side.Child = bars;
        Grid.SetColumn(side, 1);
        grid.Children.Add(side);
        Content = grid;
    }

    /// <summary>Spend as numbers: Claude at API prices and local-model tokens, this week and all time
    /// (Night Shift's "totals"; older versions don't send it, so nothing shows).</summary>
    static FrameworkElement? Spend(JsonElement t)
    {
        if (t.ValueKind != JsonValueKind.Object) return null;
        var claude = Obj(t, "claude");
        var local = Obj(t, "local");
        static string Tokens(double n) => n >= 1e6 ? (n / 1e6).ToString("0.0") + "M" : n >= 1e4 ? (n / 1e3).ToString("0") + "k" : n.ToString("N0");
        var grid = new Grid { Margin = new Thickness(0, 20, 0, 0) };
        for (int i = 0; i < 4; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
        (string Label, string Value, string Tip)[] cells =
        [
            ("Claude week", "$" + Num(claude, "week_usd").ToString("0.00"), $"{Num(claude, "week_jobs"):0} jobs this week, at API prices"),
            ("Claude total", "$" + Num(claude, "all_usd").ToString("0.00"), $"{Num(claude, "all_jobs"):0} jobs in all, at API prices"),
            ("Local week", Tokens(Num(local, "week_in") + Num(local, "week_out")), $"Tokens this week: {Num(local, "week_in"):N0} read, {Num(local, "week_out"):N0} written, {Num(local, "week_jobs"):0} jobs. No Claude usage."),
            ("Local total", Tokens(Num(local, "all_in") + Num(local, "all_out")), $"Tokens in all: {Num(local, "all_in"):N0} read, {Num(local, "all_out"):N0} written, {Num(local, "all_jobs"):0} jobs. No Claude usage."),
        ];
        for (int i = 0; i < cells.Length; i++)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 12, 0), ToolTip = cells[i].Tip };
            sp.Children.Add(Ui.Label(cells[i].Label));
            var v = WidgetKit.Num(cells[i].Value, 20);
            v.Margin = new Thickness(0, 4, 0, 0);
            sp.Children.Add(v);
            Grid.SetColumn(sp, i);
            grid.Children.Add(sp);
        }
        return grid;
    }

    static FrameworkElement StatusLine(string dotBrush, string text, bool glow)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var dot = new Grid { Width = 16, Height = 16, Margin = new Thickness(-4, 0, 6, 0) };
        if (glow) dot.Children.Add(Band.Dot("AccentGlowBrush", 16));
        dot.Children.Add(Band.Dot(dotBrush, 8));
        sp.Children.Add(dot);
        var t = Ui.Label(text, glow ? "AccentBrush" : "FaintBrush");
        t.VerticalAlignment = VerticalAlignment.Center;
        sp.Children.Add(t);
        return sp;
    }

    static TextBlock Title(string text)
    {
        var t = Band.Wrap(text, 24, weight: FontWeights.SemiBold);
        t.LineHeight = 32;
        t.Margin = new Thickness(0, 12, 0, 0);
        return t;
    }

    static TextBlock Sub(string text)
    {
        var t = Band.Wrap(text, 14, "SubTextBrush");
        t.Margin = new Thickness(0, 8, 0, 0);
        return t;
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Refresh now", () => _ = RefreshAsync());
    }

    public override void Dispose()
    {
        _timer.Stop();
        ModuleManager.ModulesChanged -= Hook;
        if (_host != null) _host.StateChanged -= OnState;
    }
}

/// <summary>A joined strip of the numbers that matter: an exchange rate, two markets, and CPU · memory, each with a trend line.</summary>
public class KeyNumbersBand : WidgetBase
{
    record Series(string Label, double Value, double First, List<double> Points, string Format, string Prefix);

    readonly DispatcherTimer _slow = new() { Interval = TimeSpan.FromMinutes(30) };
    readonly DispatcherTimer _fast = new() { Interval = TimeSpan.FromSeconds(2) };
    readonly Dictionary<string, Series> _data = new();
    readonly List<double> _cpu = new();
    double _mem;
    long _idle, _kernel, _user;
    string? _error;
    UniformGrid? _cells;
    TextBlock? _sysValue;
    Border? _sysTrend;

    public override bool FullWidth => true;
    public override bool Frameless => true;
    public override bool ShowTitle => false;

    static readonly Dictionary<string, string> MarketNames = new()
    {
        ["^GSPC"] = "S&P 500", ["GC=F"] = "Gold", ["SI=F"] = "Silver", ["^FTSE"] = "FTSE 100", ["^IXIC"] = "Nasdaq",
        ["BTC-USD"] = "Bitcoin", ["^NZ50"] = "NZX 50",
    };

    /// <summary>The pair to show: this band's own, else the first one in an Exchange Rates widget, flipped to "from GBP" style.</summary>
    string Pair
    {
        get
        {
            var own = Get("pair");
            if (System.Text.RegularExpressions.Regex.IsMatch(own, "^[A-Z]{3}/[A-Z]{3}$")) return own;
            return "GBP/NZD";
        }
    }

    List<string> Symbols => Get("symbols", "^GSPC,GC=F").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(s => s.Length <= 20 && s.All(c => char.IsLetterOrDigit(c) || c is '^' or '=' or '-' or '.')).Take(3).ToList();

    public override void Initialize()
    {
        LoadCache();
        Native.GetSystemTimes(out _idle, out _kernel, out _user);
        _fast.Tick += (_, _) => SampleSystem();
        _fast.Start();
        _slow.Tick += (_, _) => _ = RefreshAsync();
        _slow.Start();
        SampleSystem();
        Render();
        _ = RefreshAsync();
        SizeChanged += (_, e) => { if (_cells != null) _cells.Columns = e.NewSize.Width < 640 ? 2 : _cells.Children.Count; };
    }

    void LoadCache()
    {
        try
        {
            if (ReadCache() is { } json && JsonSerializer.Deserialize<Dictionary<string, Series>>(json) is { } d)
                foreach (var (k, v) in d) _data[k] = v;
        }
        catch (JsonException) { }
    }

    async Task RefreshAsync()
    {
        _error = null;
        var pair = Pair.Split('/');
        try
        {
            var start = DateTime.Today.AddDays(-30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            using var doc = JsonDocument.Parse(await WidgetKit.Web.GetStringAsync($"https://api.frankfurter.dev/v1/{start}..?base={pair[0]}&symbols={pair[1]}"));
            var pts = doc.RootElement.GetProperty("rates").EnumerateObject().OrderBy(p => p.Name)
                .Select(p => p.Value.GetProperty(pair[1]).GetDouble()).ToList();
            if (pts.Count > 0) _data["fx"] = new Series($"{pair[0]} → {pair[1]}", pts[^1], pts[0], pts, "0.0000", "");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            _error = "Couldn't reach the exchange rate service.";
        }
        foreach (var sym in Symbols)
        {
            try
            {
                using var doc = JsonDocument.Parse(await WidgetKit.Web.GetStringAsync(
                    $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(sym)}?range=1mo&interval=1d"));
                var res = doc.RootElement.GetProperty("chart").GetProperty("result")[0];
                var closes = new List<double>();
                if (res.TryGetProperty("indicators", out var ind) && ind.GetProperty("quote")[0].TryGetProperty("close", out var cl))
                    foreach (var c in cl.EnumerateArray()) if (c.ValueKind == JsonValueKind.Number) closes.Add(c.GetDouble());
                var meta = res.GetProperty("meta");
                double price = meta.TryGetProperty("regularMarketPrice", out var rp) ? rp.GetDouble() : closes.LastOrDefault();
                string cur = meta.TryGetProperty("currency", out var cu) ? cu.GetString() ?? "" : "";
                if (closes.Count > 0)
                    _data["m:" + sym] = new Series(MarketNames.GetValueOrDefault(sym) ?? sym, price, closes[0], closes,
                        price >= 1000 ? "N0" : "N2", cur == "USD" ? "$" : cur == "GBP" ? "£" : "");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or IndexOutOfRangeException or InvalidOperationException)
            {
                _error ??= "Couldn't reach Yahoo Finance.";
            }
        }
        WriteCache(JsonSerializer.Serialize(_data));
        Render();
    }

    void SampleSystem()
    {
        if (Native.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            long di = idle - _idle, dt = kernel - _kernel + user - _user;
            _idle = idle; _kernel = kernel; _user = user;
            if (dt > 0)
            {
                _cpu.Add(Math.Clamp(100.0 * (dt - di) / dt, 0, 100));
                if (_cpu.Count > 60) _cpu.RemoveAt(0);
            }
        }
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        if (Native.GlobalMemoryStatusEx(ref m)) _mem = m.dwMemoryLoad;
        if (_sysValue != null) _sysValue.Text = SysText;
        if (_sysTrend != null) _sysTrend.Child = WidgetKit.Trend(_cpu, "SubTextBrush");
    }

    string SysText => $"{(_cpu.Count > 0 ? _cpu[^1] : 0):0}% · {_mem:0}%";

    void Render()
    {
        var outer = new Border { BorderThickness = new Thickness(1) };
        outer.SetResourceReference(Border.BackgroundProperty, "TrackBrush");   // shows as the 1px lines between cells
        outer.SetResourceReference(Border.BorderBrushProperty, "TrackBrush");
        outer.SetResourceReference(Border.CornerRadiusProperty, "Radius");
        var cells = new UniformGrid { Rows = 0 };
        var items = new List<FrameworkElement>();
        if (_data.TryGetValue("fx", out var fx)) items.Add(Cell(fx, "1M"));
        else items.Add(Cell(Pair.Replace("/", " → "), "…", _error ?? "Loading…", "SubTextBrush", null));
        foreach (var sym in Symbols)
            items.Add(_data.TryGetValue("m:" + sym, out var s) ? Cell(s, "1M")
                : Cell(MarketNames.GetValueOrDefault(sym) ?? sym, "…", _error ?? "Loading…", "SubTextBrush", null));
        var sys = Cell("CPU · Memory", SysText, "CPU trend, last 2 min", "SubTextBrush", WidgetKit.Trend(_cpu, "SubTextBrush"));
        items.Add(sys);
        cells.Columns = ActualWidth is > 0 and < 640 ? 2 : items.Count;
        double r = Math.Max(0, (Application.Current.TryFindResource("Radius") is CornerRadius cr ? cr.TopLeft : 12) - 1);
        for (int i = 0; i < items.Count; i++)
        {
            var b = (Border)items[i];
            // Cells touch the outer rounded corners, so round theirs too; 1px gaps show the line colour.
            bool first = i == 0, last = i == items.Count - 1;
            b.CornerRadius = new CornerRadius(first ? r : 0, last ? r : 0, last ? r : 0, first ? r : 0);
            b.Margin = new Thickness(first ? 0 : 1, 0, 0, 0);
            cells.Children.Add(b);
        }
        _cells = cells;
        outer.Child = cells;
        Content = outer;
    }

    FrameworkElement Cell(Series s, string range)
    {
        double pct = s.First != 0 ? (s.Value - s.First) / s.First * 100 : 0;
        string brush = pct >= 0 ? "SuccessBrush" : "DangerBrush";
        return Cell(s.Label, s.Prefix + s.Value.ToString(s.Format, CultureInfo.CurrentCulture),
            $"{(pct >= 0 ? "▲" : "▼")} {Math.Abs(pct):0.00}% · {range}", brush, WidgetKit.Trend(s.Points, brush));
    }

    Border Cell(string label, string value, string change, string changeBrush, FrameworkElement? trend)
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Label(label));
        var v = Band.Big(value, 32, 40);
        // On narrow windows a long value shrinks a little rather than wrapping or being cut off.
        sp.Children.Add(new Viewbox { Child = v, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                                      HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) });
        var c = WidgetKit.Num(change, 13, changeBrush);
        c.TextWrapping = TextWrapping.Wrap;
        c.TextTrimming = TextTrimming.None;
        c.Margin = new Thickness(0, 8, 0, 0);
        sp.Children.Add(c);
        var t = new Border { Height = 28, Margin = new Thickness(0, 8, 0, 0), Child = trend };
        sp.Children.Add(t);
        if (label == "CPU · Memory") { _sysValue = v; _sysTrend = t; }
        var cell = new Border { Padding = new Thickness(24), Child = sp };
        cell.SetResourceReference(Border.BackgroundProperty, "BgBrush");
        return cell;
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Change currency pair…", () =>
        {
            var s = HubDialog.Prompt(Owner, "Currency pair", "Two currency codes, from and to.", Pair, "e.g. GBP/NZD");
            if (string.IsNullOrWhiteSpace(s)) return;
            var parts = s.ToUpperInvariant().Split(new[] { '/', ' ', '-', '>' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts.Any(p => !System.Text.RegularExpressions.Regex.IsMatch(p, "^[A-Z]{3}$")))
            { HubDialog.Alert(Owner, "Currency pair", "Use two three-letter codes, like GBP/NZD."); return; }
            Set("pair", $"{parts[0]}/{parts[1]}");
            _data.Remove("fx");
            _ = RefreshAsync();
        });
        yield return Ui.Item("Change markets…", () =>
        {
            var s = HubDialog.Prompt(Owner, "Markets", "Up to three Yahoo Finance symbols, separated by commas.", string.Join(", ", Symbols), "e.g. ^GSPC, GC=F");
            if (s == null) return;
            Set("symbols", s.ToUpperInvariant().Replace(" ", ""));
            _ = RefreshAsync();
        });
        yield return Ui.Item("Refresh now", () => _ = RefreshAsync());
    }

    public override void Dispose() { _fast.Stop(); _slow.Stop(); }
}

/// <summary>A row of chips: each module with a dot and its state in words. Click one to open it.</summary>
public class ModuleChipsBand : WidgetBase
{
    readonly List<ModuleHost> _hooked = new();

    public override bool FullWidth => true;
    public override bool Frameless => true;
    public override bool ShowTitle => false;

    public override void Initialize()
    {
        ModuleManager.ModulesChanged += Rebuild;
        Rebuild();
    }

    void Rebuild()
    {
        foreach (var h in _hooked) h.StateChanged -= OnState;
        _hooked.Clear();
        foreach (var h in ModuleManager.All) { h.StateChanged += OnState; _hooked.Add(h); }
        Render();
    }

    void OnState() => Dispatcher.BeginInvoke(Render);

    void Render()
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 40, 0) };
        var label = Ui.Label("Modules");
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 16, 8);
        wrap.Children.Add(label);
        foreach (var h in ModuleManager.All)
        {
            var (brush, word) = h.State switch
            {
                ModuleState.Running => ("AccentBrush", "running"),
                ModuleState.Starting => ("WarningBrush", "starting"),
                ModuleState.Failed => ("DangerBrush", "failed"),
                _ => ("OffBrush", "stopped"),
            };
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var dot = Band.Dot(brush, 6);
            dot.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(dot);
            row.Children.Add(Ui.Text(h.Entry.Name, 13, "Text2Brush"));
            var w = Ui.Text(word, 13, "FaintBrush");
            w.Margin = new Thickness(6, 0, 0, 0);
            row.Children.Add(w);
            var chip = new Button { Content = row, Margin = new Thickness(0, 0, 8, 8), ToolTip = $"Open {h.Entry.Name}" };
            chip.Styled("PillButton");
            var id = h.Entry.Id;
            chip.Click += (_, _) => (Owner as MainWindow)?.Navigate("module:" + id);
            wrap.Children.Add(chip);
        }
        var add = new Button { Content = "+ Add module", Margin = new Thickness(0, 0, 8, 8), ToolTip = "Add a hub module (a project folder with a manifest.json)" };
        add.Styled("PillButton");
        add.Click += (_, _) => ModuleManager.AddInteractive(Owner);
        if (ModuleManager.All.Count == 0) wrap.Children.Add(add);
        Content = wrap;
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        yield return Ui.Item("Add module…", () => ModuleManager.AddInteractive(Owner));
    }

    public override void Dispose()
    {
        ModuleManager.ModulesChanged -= Rebuild;
        foreach (var h in _hooked) h.StateChanged -= OnState;
    }
}
