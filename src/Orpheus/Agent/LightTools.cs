using System.Text.Json.Nodes;
using Orpheus.Services;
using Orpheus.Widgets;

namespace Orpheus.Agent;

/// <summary>The smart lights, for Claude and for undoing. Uses the ones the dashboard is already talking to, or connects for a moment.</summary>
static class LightTools
{
    static async Task<T> With<T>(Func<LightsWidget, Task<T>> f)
    {
        if (MainWindow.Current?.Lights is { } open) { await open.Settle(); return await f(open); }
        var own = new LightsWidget { Config = DashPanels.Store("lights"), Host = MainWindow.Current };
        own.Initialize();
        try { await own.Settle(); return await f(own); }
        finally { own.Dispose(); }
    }

    /// <summary>Sets each light in <paramref name="states"/> as it was kept. Returns the names of any that didn't answer.</summary>
    public static Task<List<string>> Put(JsonObject states) => With(async w =>
    {
        var names = w.Names.ToDictionary(n => n.Id, n => n.Name);
        var missed = new List<string>();
        foreach (var (id, state) in states)
            if (state is JsonObject s && !await w.PutState(id, s)) missed.Add(names.GetValueOrDefault(id, "a light that's been removed"));
        return missed;
    });

    public static Task<(string, bool)> Call(string action, string which, string value, string session) => With(async w =>
    {
        var all = w.Names.ToList();
        if (all.Count == 0) return ("No smart lights are set up. The user can add the Smart lights panel to the dashboard and right-click it to set them up.", true);
        if (action is "" or "list") return (w.Describe(), false);
        var chosen = which.Trim().Length == 0 || which.Trim().Equals("all", StringComparison.OrdinalIgnoreCase) ? all
            : all.Where(l => l.Name.Equals(which.Trim(), StringComparison.OrdinalIgnoreCase)) is var exact && exact.Any() ? exact.ToList()
            : all.Where(l => l.Name.Contains(which.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        if (chosen.Count == 0) return ($"No light called \"{which}\". There are: {string.Join(", ", all.Select(l => l.Name))}.", true);
        (string Op, int Value, string Said)? act = action switch
        {
            "on" => ("power", 1, "Turned on"), "off" => ("power", 0, "Turned off"),
            "brightness" when int.TryParse(value.Trim().TrimEnd('%'), out var n) && n is >= 1 and <= 100 => ("level", n, $"Set to {n}%:"),
            "colour" when LightsWidget.ColourNames.ToList().FindIndex(c => c.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase)) is >= 0 and var i => ("colour", i, $"Set to {value.Trim().ToLowerInvariant()}:"),
            _ => null,
        };
        if (act is not { } a) return ($"action must be list, on, off, brightness (value 1 to 100) or colour (value one of {string.Join(", ", LightsWidget.ColourNames)}).", true);
        JsonObject before = new(), after = new();
        var done = new List<string>();
        var missed = new List<string>();
        foreach (var l in chosen)
        {
            var was = w.State(l.Id);
            if (was == null || !await w.Change(l.Id, a.Op, a.Value)) { missed.Add(l.Name); continue; }
            before[l.Id] = was;
            after[l.Id] = w.State(l.Id);
            done.Add(l.Name);
        }
        var miss = missed.Count > 0 ? $" {string.Join(" and ", missed)} didn't answer." : "";
        if (done.Count == 0) return (miss.Trim(), true);
        var what = $"{a.Said} {(done.Count == all.Count && all.Count > 1 ? "all the lights" : string.Join(" and ", done))}";
        var c = AgentJournal.Add(new AgentChange { Session = session, Kind = "light", Target = done.Count == 1 ? chosen.First(x => x.Name == done[0]).Id : "", What = what, Before = before, After = after });
        return ($"{what}.{miss} (change {c.Id})", false);
    });
}
