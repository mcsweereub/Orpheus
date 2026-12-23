using System.Text.Json;
using Orpheus.Models;

namespace Orpheus.Services;

/// <summary>Dashboard layouts saved under a name: which panels are shown, where and how big on each screen size, and how the Swarm is shown.</summary>
public static partial class DashPanels
{
    public const int MaxLayouts = 30, MaxLayoutName = 40;

    public static IReadOnlyList<SavedLayout> Layouts => Settings.Layouts;

    static T Copy<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    /// <summary>The size of screen the dashboard is on now (x, m or s), once it has been shown.</summary>
    public static string Screen { get; set; } = "";

    static SavedLayout Current(string name) => new()
    {
        Name = name, Screen = Screen, Order = FullOrder(), Hidden = Settings.Hidden.ToList(), Spots = CopySpots(), Hero = new(Settings.Hero), Placed = new(Settings.Placed),
        // Panels you added go with it, so it still works after one has been removed.
        Panels = Copy(Settings.Panels.Where(p => !Types.Contains(p.Id) && Shown(p.Id)).ToList()),
    };

    public static string LayoutName(string name) => new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim() is var n && n.Length > MaxLayoutName ? n[..MaxLayoutName].Trim() : n;

    public static SavedLayout? FindLayout(string name) => Settings.Layouts.FirstOrDefault(l => string.Equals(l.Name, LayoutName(name), StringComparison.CurrentCultureIgnoreCase));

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
        if (FindLayout(name) is { } other && other != it) return $"There's already a layout called “{other.Name}”.";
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
        _before = Current("");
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

    static void Put(SavedLayout l)
    {
        l = Copy(l);
        // One that was removed since comes back; one that's still here keeps the options it has now.
        foreach (var p in l.Panels) if (TypeOf(p.Id) == null) Settings.Panels.Add(p);
        Settings.Order = l.Order.Where(i => TypeOf(i) != null).ToList();
        // Panels added since it was saved aren't part of it, but aren't lost: they wait under Add widget.
        Settings.Hidden = l.Hidden.Concat(Settings.Panels.Select(p => p.Id).Where(i => !Types.Contains(i) && !l.Panels.Any(p => p.Id == i))).Distinct().ToList();
        (Settings.Spots, Settings.Hero, Settings.Placed) = (l.Spots, l.Hero, l.Placed);
        Settings.Moves++;
        Clean(Settings);
        ConfigService.SaveSoon();
        Outside?.Invoke();
    }

    /// <summary>Whether the dashboard is this layout at the moment.</summary>
    public static bool IsNow(SavedLayout l)
    {
        static string Hero(Dictionary<string, string> h, string s) => h.GetValueOrDefault(s) ?? "";
        var on = Ids.Where(Shown).ToHashSet();
        var then = l.Order.Where(i => !l.Hidden.Contains(i)).ToHashSet();
        if (!on.SetEquals(then) || Hero(l.Hero, "m") != Hero(Settings.Hero, "m") || Hero(l.Hero, "x") != Hero(Settings.Hero, "x")) return false;
        foreach (var t in Tiers)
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
        var t = new[] { l.Screen, "m", "x", "s" }.FirstOrDefault(s => l.Spots.GetValueOrDefault(s) is { Count: > 0 }) ?? "m";
        var gone = l.Hidden.ToHashSet();
        if (l.Spots.GetValueOrDefault(t) is { Count: > 0 } s)
            return (t, s.Where(p => !gone.Contains(p.Key) && l.Order.Contains(p.Key) && p.Value[0] >= 0 && p.Value[2] > 0 && p.Value[3] > 0).ToDictionary(p => p.Key, p => p.Value));
        var hero = l.Hero.GetValueOrDefault("m") ?? "beside:right";
        return ("m", Plan("m", hero.Split(':')[0], hero.Split(':')[1]).Where(p => !gone.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value));
    }
}
