using System.Text.Json;
using Orpheus.Models;

namespace Orpheus.Services;

/// <summary>
/// A laptop and an ultrawide each have their own dashboard: which panels are shown, where and how big, and how the Swarm is shown.
/// What the panels themselves hold (options, notes) is shared. Either can be saved under a name, for that size of screen only.
/// </summary>
public static partial class DashPanels
{
    public const int MaxLayouts = 30, MaxLayoutName = 40;

    public static IReadOnlyList<SavedLayout> Layouts => Settings.Layouts;

    static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    /// <summary>The size of screen the dashboard is on now (x, m or s), once it has been shown.</summary>
    public static string Screen { get; set; } = "";

    static string? _as;
    /// <summary>Which of the two is being worked on: "x" an ultrawide, "m" anything smaller. The one on screen, unless inside On().</summary>
    public static string Side => _as ?? SideOf(Screen);
    public static string SideOf(string screen) => screen == "x" ? "x" : "m";
    static string[] TiersOf(string side) => side == "x" ? ["x"] : ["m", "s"];

    static T On<T>(string side, Func<T> f)
    {
        var was = _as;
        _as = SideOf(side);
        try { return f(); }
        finally { _as = was; }
    }

    static void Fork()
    {
        Settings.WideOrder ??= Settings.Order.ToList();
        Settings.WideHidden ??= Settings.Hidden.ToList();
    }

    static List<string> Order
    {
        get { if (Side != "x") return Settings.Order; Fork(); return Settings.WideOrder!; }
        set { if (Side != "x") Settings.Order = value; else { Fork(); Settings.WideOrder = value; } }
    }
    static List<string> Hidden
    {
        get { if (Side != "x") return Settings.Hidden; Fork(); return Settings.WideHidden!; }
        set { if (Side != "x") Settings.Hidden = value; else { Fork(); Settings.WideHidden = value; } }
    }

    /// <summary>What the other size of screen hides, or null while there's only been one.</summary>
    static List<string>? Elsewhere => Settings.WideHidden == null ? null : Side == "x" ? Settings.Hidden : Settings.WideHidden;
    static void NotElsewhere(string id) { if (Elsewhere is { } there && !Types.Contains(id) && !there.Contains(id)) there.Add(id); }

    static SavedLayout Current(string name)
    {
        var tiers = TiersOf(Side);
        return new()
        {
            Name = name, Screen = tiers.Contains(Screen) ? Screen : tiers[0], Order = FullOrder(), Hidden = Hidden.ToList(),
            Spots = CopySpots().Where(t => tiers.Contains(t.Key)).ToDictionary(t => t.Key, t => t.Value),
            Hero = Settings.Hero.Where(h => h.Key == Side).ToDictionary(h => h.Key, h => h.Value),
            Placed = Settings.Placed.Where(h => tiers.Contains(h.Key)).ToDictionary(h => h.Key, h => h.Value),
            // Panels you added go with it, so it still works after one has been removed.
            Panels = Copy(Settings.Panels.Where(p => !Types.Contains(p.Id) && Shown(p.Id)).ToList()),
        };
    }

    public static string LayoutName(string name) => new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim() is var n && n.Length > MaxLayoutName ? n[..MaxLayoutName].Trim() : n;

    /// <summary>The layout with this name for this size of screen; the other size may have one with the same name.</summary>
    public static SavedLayout? FindLayout(string name, string? side = null) => Settings.Layouts.FirstOrDefault(l => SideOf(l.Screen) == (side ?? Side) && string.Equals(l.Name, LayoutName(name), StringComparison.CurrentCultureIgnoreCase));

    /// <summary>Saves the dashboard as it is now, replacing one with the same name. Null, or why it couldn't be saved.</summary>
    public static string? SaveLayoutAs(string name)
    {
        name = LayoutName(name);
        if (name.Length == 0) return "Give the layout a name.";
        var made = Current(name);
        if (FindLayout(name) is { } old) { made.Id = old.Id; Settings.Layouts[Settings.Layouts.IndexOf(old)] = made; }
        else if (Settings.Layouts.Count >= MaxLayouts) return $"There are {MaxLayouts} saved layouts already. Delete one first.";
        else Settings.Layouts.Add(made);
        ConfigService.SaveSoon();
        return null;
    }

    public static string? RenameLayout(string id, string name)
    {
        name = LayoutName(name);
        if (Settings.Layouts.FirstOrDefault(l => l.Id == id) is not { } it) return "That layout is gone.";
        if (name.Length == 0) return "Give the layout a name.";
        if (FindLayout(name, SideOf(it.Screen)) is { } other && other != it) return $"There's already a layout called “{other.Name}”.";
        it.Name = name;
        ConfigService.SaveSoon();
        return null;
    }

    public static void DeleteLayout(string id) { Settings.Layouts.RemoveAll(l => l.Id == id); ConfigService.SaveSoon(); }

    static SavedLayout? _before;

    /// <summary>Puts a saved layout on the dashboard. What was there is remembered until the next time, for Undo.</summary>
    public static bool UseLayout(string id)
    {
        if (Settings.Layouts.FirstOrDefault(l => l.Id == id) is not { } it) return false;
        _before = On(it.Screen, () => Current(""));
        Put(it);
        return true;
    }

    public static bool UndoLayout()
    {
        if (_before is not { } was) return false;
        _before = null;
        Put(was);
        return true;
    }

    static void Put(SavedLayout l) => On(l.Screen, () => { PutHere(Copy(l)); return true; });

    static void PutHere(SavedLayout l)
    {
        // One that was removed since comes back; one that's still here keeps the options it has now.
        foreach (var p in l.Panels) if (TypeOf(p.Id) == null) { Settings.Panels.Add(p); NotElsewhere(p.Id); }
        Order = l.Order.Where(i => TypeOf(i) != null).ToList();
        // Panels added since it was saved aren't part of it, but aren't lost: they wait under Add widget.
        Hidden = l.Hidden.Concat(Settings.Panels.Select(p => p.Id).Where(i => !Types.Contains(i) && !l.Panels.Any(p => p.Id == i))).Distinct().ToList();
        void Take<T>(Dictionary<string, T> to, Dictionary<string, T> from, params string[] keys) { foreach (var k in keys) if (from.TryGetValue(k, out var v)) to[k] = v; else to.Remove(k); }
        Take(Settings.Spots, l.Spots, TiersOf(Side));
        Take(Settings.Hero, l.Hero, Side);
        Take(Settings.Placed, l.Placed, TiersOf(Side));
        Settings.Moves++;
        Clean(Settings);
        ConfigService.SaveSoon();
        Outside?.Invoke();
    }

    /// <summary>Whether the dashboard on its size of screen is this layout at the moment.</summary>
    public static bool IsNow(SavedLayout l) => On(l.Screen, () => Same(l));

    static bool Same(SavedLayout l)
    {
        static string Hero(Dictionary<string, string> h, string s) => h.GetValueOrDefault(s) ?? "";
        var on = Ids.Where(Shown).ToHashSet();
        var then = l.Order.Where(i => !l.Hidden.Contains(i)).ToHashSet();
        if (!on.SetEquals(then) || Hero(l.Hero, Side) != Hero(Settings.Hero, Side)) return false;
        foreach (var t in TiersOf(Side))
        {
            // A screen size either hasn't seen yet has no places to compare.
            if (l.Spots.GetValueOrDefault(t) is not { Count: > 0 } a || Settings.Spots.GetValueOrDefault(t) is not { Count: > 0 } b) continue;
            if (on.Any(i => a.TryGetValue(i, out var x) && b.TryGetValue(i, out var y) && !x.SequenceEqual(y))) return false;
        }
        return true;
    }

    /// <summary>A saved layout on the screen it was saved on, for its small picture, or another if it has no places for that one.</summary>
    public static (string Screen, Dictionary<string, int[]> Spots) Look(SavedLayout l)
    {
        var side = SideOf(l.Screen);
        var t = TiersOf(side).Prepend(l.Screen).FirstOrDefault(s => l.Spots.GetValueOrDefault(s) is { Count: > 0 }) ?? side;
        var gone = l.Hidden.ToHashSet();
        if (l.Spots.GetValueOrDefault(t) is { Count: > 0 } s)
            return (t, s.Where(p => !gone.Contains(p.Key) && l.Order.Contains(p.Key) && p.Value[0] >= 0 && p.Value[2] > 0 && p.Value[3] > 0).ToDictionary(p => p.Key, p => p.Value));
        var hero = l.Hero.GetValueOrDefault(side) ?? (side == "x" ? "under:centre" : "beside:right");
        return (side, Plan(side, hero.Split(':')[0], hero.Split(':')[1]).Where(p => !gone.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value));
    }
}
