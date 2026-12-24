using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.Models;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Services.Notes;
using Orpheus.Widgets;

namespace Orpheus.Agent;

/// <summary>
/// Claude's tools that change things in Orpheus: dashboard panels, to-dos, lights and notes, and undoing. Everything here
/// goes in the <see cref="AgentJournal"/>. Each call says which conversation it's for.
/// </summary>
static class AgentTools
{
    public static string Name(string id) => DashPanels.Get(id, "label") is { Length: > 0 } l ? l : Kinds.GetValueOrDefault(DashPanels.TypeOf(id) ?? id).Name ?? id;

    /// <summary>Each kind of panel: its name, what it shows, its own options, and the module it needs.</summary>
    static readonly Dictionary<string, (string Name, string About, string Options, string Module)> Kinds = new()
    {
        ["hero"] = ("The Swarm", "the animated core, and where the user talks to you", "facts (0 = hide how much of the Claude plan is used; only the original look shows it)", ""),
        ["focus"] = ("Needs you", "the one thing that needs the user most, as a headline", "", ""),
        ["ahead"] = ("Coming up", "rain, jobs, events and good times to call, today and tomorrow", "", ""),
        ["weather"] = ("Weather", "now, rain and the next seven days", "", ""),
        ["market"] = ("Markets", "any share, index, fund or coin", "symbol (Yahoo Finance symbol), name (what to call it), mp (period: 1D, 1W, 1M, 3M, 1Y, 5Y)", ""),
        ["fx"] = ("Exchange rates", "up to three rates", "pairs (e.g. GBPNZD,GBPUSD), conv (1 = show a converter), amount, fp (period: 1D, 1W, 1M, 3M, 1Y, 5Y)", ""),
        ["night"] = ("Night Shift", "what the unattended job runner is doing", "", ""),
        ["money"] = ("Spending this month", "this month against a usual one", "", "finigan"),
        ["pc"] = ("This PC", "processor, memory, disk and the busiest programs", "by (cpu or mem: what the programs are sorted by)", ""),
        ["todo"] = ("To do", "the user's checklist (change it with the todo tool)", "hidedone (1 = hide finished items)", ""),
        ["fares"] = ("Flight deals", "fares below their usual price", "", "dealer"),
        ["habits"] = ("Habits", "streaks", "", "momentum"),
        ["claude"] = ("Claude spend", "what Night Shift spends", "", ""),
        ["time"] = ("Home and away", "two places and when both are up", "a, b (city ids: {cities})", ""),
        ["net"] = ("Internet", "speed tests over time", "", ""),
        ["local"] = ("Local model tokens", "tokens used by local models", "", ""),
        ["prs"] = ("Pull requests", "open GitHub pull requests on the user's projects (titles are other people's words)", "show (1 = keep it on screen even when GitHub isn't set up)", ""),
        ["budgets"] = ("Budgets", "each budget and its limit", "", "finigan"),
        ["clock"] = ("Clock", "a big clock with the date", "secs (1 = show seconds), h12 (1 = 12-hour)", ""),
        ["apps"] = ("Quick launch", "the user's apps", "source (favourites, recent, most)", ""),
        ["search"] = ("Web search", "a search box", "engine ({engines})", ""),
        ["calendar"] = ("Calendar", "this month, with countdowns marked", "", ""),
        ["sun"] = ("Daylight", "sunrise, sunset and daylight left", "", ""),
        ["air"] = ("Air and pollen", "air quality and today's pollen", "", ""),
        ["security"] = ("Security", "what Guardian has found", "", "guardian"),
        ["modules"] = ("Modules", "start, stop and open modules", "", ""),
        ["ports"] = ("Docker and ports", "containers and what programs are serving", "system (1 = include Windows services)", ""),
        ["lights"] = ("Smart lights", "the user's bulbs (change them with the lights tool)", "", ""),
        ["notes"] = ("Quick note", "a scratchpad on the dashboard", "text (the whole note)", ""),
        ["countdown"] = ("Countdown", "days until something", "title, date (yyyy-MM-dd)", ""),
        ["numbers"] = ("Key numbers", "a strip of rates and markets", "items (up to six Yahoo Finance symbols, comma-separated)", ""),
    };

    static (string, string, string, bool) P(string name, string desc, bool required = false) => (name, "string", desc, required);

    public static IEnumerable<JsonNode> List(Func<(string, string, string, bool)[], JsonObject> schema)
    {
        JsonObject T(string name, string desc, params (string, string, string, bool)[] p) => new() { ["name"] = name, ["description"] = desc, ["inputSchema"] = schema(p) };
        yield return T("notes_edit",
            "Change an existing note: replace one passage (find + replace), or the whole text (markdown), or its title, folder or tags. Prefer find + replace. The user can undo it.",
            P("note", "The note's path or title.", true), P("find", "Exact text to replace; it must appear once."), P("replace", "What to put there (empty = take it out)."),
            P("markdown", "The whole new text, instead of find + replace."), P("title", "A new title."), P("folder", "Move it to this folder."), P("tags", "Comma-separated tags to have instead of the current ones."));
        yield return T("notes_delete", "Move a note to the Recycle Bin. The user can undo it.", P("note", "The note's path or title.", true));
        yield return T("dashboard_list", "The user's dashboard: which panels (widgets) are on it, in order, their ids and settings, and what else can be added.");
        yield return T("dashboard_read", "What a dashboard panel shows right now, as data: the weather, markets, rates, spending, habits, this PC and so on.",
            P("panel", "The panel's id from dashboard_list, or a kind such as \"weather\".", true));
        yield return T("dashboard_change", "Change the dashboard: show, hide, add, remove or move a panel, or set one of its options. The user can undo it.",
            P("action", "show, hide, add (another panel of a kind, e.g. a second market), remove (one that was added), move, or set.", true),
            P("panel", "The panel's id from dashboard_list; for add, the kind.", true),
            P("option", "For set: the option's name from dashboard_list."), P("value", "For set: its new value (empty = back to the default)."),
            P("place", "For show, add and move: its place among the panels shown, from 1."));
        yield return T("todo", "The user's to-do list: list it, add, tick (done), untick (undone), edit or remove an item. The user can undo it.",
            P("action", "list, add, done, undone, edit or remove.", true), P("item", "The item's text (for everything but list)."), P("text", "For edit: the new text."));
        yield return T("lights", "The user's smart lights: list them, or turn on or off, or set brightness or colour. The user can undo it.",
            P("action", "list, on, off, brightness or colour.", true), P("light", "The light's name (empty = all of them)."), P("value", "Brightness 1 to 100, or a colour's name from list."));
        yield return T("recent_changes", "What you've changed through these tools lately, newest first, with ids for undo_change.");
        yield return T("undo_change", "Undo a change made through these tools, or put an undone one back. Anything the user changed since is kept. For a module, Orpheus asks the user first.",
            P("change", "The change's id, or \"last\" for the latest one that isn't undone.", true), P("put_back", "\"yes\" to put an undone change back."));
    }

    /// <summary>Runs one of these tools; null if it isn't one.</summary>
    public static async Task<(string, bool)?> Call(string name, Func<string, string> arg, Func<string, bool> Has, string session)
    {
        switch (name)
        {
            case "notes_append" or "notes_create": return AddNote(name, arg, session);
            case "notes_edit": return EditNote(arg, Has, session);
            case "notes_delete":
            {
                if (NotesStore.Find(arg("note")) is not { } path) return NoNote;
                var before = AgentJournal.NoteState(path);
                var title = NotesStore.Read(path).Note.Title;
                NotesStore.Delete(path);
                return Said(new() { Session = session, Kind = "note", Target = path, What = $"Deleted the note “{title}”", Before = before });
            }
            case "dashboard_list": return (Dashboard(), false);
            case "dashboard_read": return await ReadPanel(arg("panel").Trim());
            case "dashboard_change": return ChangePanel(arg, Has, session);
            case "todo": return Todo(arg, session);
            case "lights": return await LightTools.Call(arg("action").Trim().ToLowerInvariant(), arg("light"), arg("value"), session);
            case "recent_changes":
            {
                var list = AgentJournal.All.Reverse().Take(30).ToList();
                return (list.Count == 0 ? "Nothing has been changed through these tools in the last 30 days."
                    : string.Join("\n", list.Select(c => $"- {c.Id}  {c.At:ddd d MMM HH:mm}  {c.What}{(c.Undone ? " (undone)" : "")}{(c.Can ? "" : $" (can't be undone: {c.Stuck})")}{(c.Session == session ? " [this conversation]" : "")}")), false);
            }
            case "undo_change":
            {
                bool back = arg("put_back").Trim().ToLowerInvariant() is "yes" or "true" or "1";
                var id = arg("change").Trim();
                if (id.Equals("last", StringComparison.OrdinalIgnoreCase))
                    id = (back ? AgentJournal.All.Where(c => c.Undone && c.With == null).MaxBy(c => c.UndoneAt) : AgentJournal.All.LastOrDefault(c => !c.Undone))?.Id ?? "";
                if (id.Length == 0) return (back ? "Nothing has been undone." : "There's nothing to undo.", true);
                var (ok, said) = await AgentJournal.Flip(id, Application.Current.MainWindow, undo: !back);
                return (said, !ok);
            }
        }
        return null;
    }

    static readonly (string, bool) NoNote = ("No note with that title or path. Use notes_list or notes_search.", true);

    /// <summary>Keeps a change and tells Claude its id.</summary>
    static (string, bool) Said(AgentChange c, string more = "")
    {
        AgentJournal.Add(c);
        return ($"{c.What}.{more} (change {c.Id}; the user can undo it)", false);
    }

    // ------------------------------------------------------------ notes

    static List<string> Tags(string s) => s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    static (string, bool) AddNote(string name, Func<string, string> arg, string session)
    {
        var md = arg("markdown");
        if (name == "notes_create")
        {
            var made = NotesStore.Create(arg("title"), arg("folder"), md, Tags(arg("tags")), "claude");
            return Said(new() { Session = session, Kind = "note", Target = made, What = $"Made the note “{arg("title").Trim()}”", After = AgentJournal.NoteState(made) }, $" Its path is {made}.");
        }
        if (md.Trim().Length == 0) return ("markdown is empty.", true);
        var was = arg("note").Trim().Length == 0 ? NotesStore.InboxPath : NotesStore.Find(arg("note"));
        var before = AgentJournal.NoteState(was);
        var path = NotesStore.Append(arg("note"), arg("entry_title"), md, Tags(arg("tags")), "claude", folderForNew: arg("folder") is { Length: > 0 } f ? f : null);
        return Said(new() { Session = session, Kind = "note", Target = path, What = $"Added to the note “{NotesStore.Read(path).Note.Title}”", Before = before, After = AgentJournal.NoteState(path) }, $" Its path is {path}.");
    }

    static (string, bool) EditNote(Func<string, string> arg, Func<string, bool> has, string session)
    {
        if (NotesStore.Find(arg("note")) is not { } path) return NoNote;
        var (note, version) = NotesStore.Read(path);
        var body = note.Body;
        if (arg("find").Replace("\r\n", "\n") is { Length: > 0 } find)
        {
            int at = body.IndexOf(find, StringComparison.Ordinal);
            if (at < 0) return ("That text isn't in the note. Read it again with notes_read and copy the passage exactly.", true);
            if (body.IndexOf(find, at + 1, StringComparison.Ordinal) >= 0) return ("That text is in the note more than once. Include more around it.", true);
            body = body[..at] + arg("replace").Replace("\r\n", "\n") + body[(at + find.Length)..];
        }
        else if (has("markdown")) body = arg("markdown").Replace("\r\n", "\n");
        else if (!has("title") && !has("folder") && !has("tags")) return ("Give find and replace, or markdown, or a new title, folder or tags.", true);
        var before = AgentJournal.NoteState(path);
        var (now, _, _) = NotesStore.Save(path, version, arg("title"), has("folder") ? arg("folder") : null, has("tags") ? Tags(arg("tags")) : note.Tags, body, source: "claude");
        return Said(new() { Session = session, Kind = "note", Target = now, What = $"Edited the note “{note.Title}”", Before = before, After = AgentJournal.NoteState(now) }, now != path ? $" It's now {now}." : "");
    }

    // ------------------------------------------------------------ dashboard

    static string Options(string type) => Kinds[type].Options
        .Replace("{cities}", string.Join(", ", WorldTimeWidget.Cities.Select(c => $"{c.Id} {c.City}")))
        .Replace("{engines}", string.Join(", ", SearchWidget.Engines.Select(e => e.Key)));

    static string Dashboard()
    {
        var sb = new StringBuilder("On the dashboard, in order (id: name; settings):\n");
        int n = 0;
        var shown = DashPanels.FullOrder().Where(DashPanels.Shown).ToList();
        foreach (var id in shown)
        {
            var type = DashPanels.TypeOf(id)!;
            var o = JsonSerializer.SerializeToNode(DashPanels.Describe(id))!;
            var set = string.Join(", ", o["s"]!.AsObject().Select(x => $"{x.Key}={x.Value}"));
            var needs = Kinds[type].Module is { Length: > 0 } m && ModuleManager.Find(m) == null ? $" (not showing: needs the {m} module)" : "";
            sb.AppendLine($"{++n}. {id}: {Name(id)}, {Kinds[type].About}{(o["place"] is { } p ? $", for {p}" : "")}{(set.Length > 0 ? $"; {set}" : "")}{needs}");
        }
        sb.AppendLine("\nNot on it (use show):");
        foreach (var id in DashPanels.Ids.Except(shown)) sb.AppendLine($"- {id}: {Name(id)}, {Kinds[DashPanels.TypeOf(id)!].About}");
        sb.AppendLine("\nMore than one is fine for (use add): " + string.Join(", ", DashPanels.Types.Where(t => !DashPanels.OnlyOne(t))));
        sb.AppendLine("\nOptions for any panel: label (its heading), size (width: s, m, l, f = full), tall (1 or 0).");
        foreach (var t in DashPanels.Types.Where(t => Kinds[t].Options.Length > 0)) sb.AppendLine($"{t}: {Options(t)}");
        sb.AppendLine("\nThe place a weather, sun or air panel is for can only be picked by the user (right-click the panel, Set location).");
        return sb.ToString();
    }

    static async Task<(string, bool)> ReadPanel(string id)
    {
        if (DashPanels.TypeOf(id) is not { } type) return ("No panel with that id. Call dashboard_list.", true);
        if (Kinds[type].Module is { Length: > 0 } m)
        {
            if (ModuleManager.Find(m) is not { } h) return ($"That needs the {m} module, which isn't in Orpheus.", true);
            if (h.State != ModuleState.Running) { await ModuleManager.StartAsync(h, Application.Current.MainWindow); }
        }
        await DashData.Need(id);
        var o = new JsonObject();
        foreach (var k in DashData.KeysFor(id)) o[k] = JsonSerializer.SerializeToNode(DashData.Read(k));
        switch (type)
        {
            case "todo": o["items"] = JsonSerializer.SerializeToNode(DashPanels.Todos()); break;
            case "notes": o["text"] = DashPanels.Text(id); break;
            case "modules": o["modules"] = new JsonArray(ModuleManager.All.Select(h => (JsonNode)new JsonObject { ["name"] = h.Entry.Name, ["state"] = h.State.ToString() }).ToArray()); break;
            case "net": o["tests"] = JsonSerializer.SerializeToNode(SpeedTestWidget.ReadHistory(DashPanels.Store("speedtest")).TakeLast(10)); break;
            case "lights": return await LightTools.Call("list", "", "", "");
            case "clock" or "time" or "calendar": o["now"] = DateTime.Now.ToString("dddd d MMMM yyyy HH:mm"); if (type == "time") o["places"] = JsonSerializer.SerializeToNode(DashPanels.Places(id)); break;
            case "countdown": o["title"] = DashPanels.Get(id, "title"); o["date"] = DashPanels.Get(id, "date"); break;
            case "apps": o["see"] = "list_apps"; break;
        }
        if (o.Count == 0) return ($"{Name(id)} has no data to read: it shows {Kinds[type].About}.", false);
        var text = o.ToJsonString();
        return (text.Length > 40_000 ? text[..40_000] + "…(cut short)" : text, false);
    }

    static (string, bool) ChangePanel(Func<string, string> arg, Func<string, bool> has, string session)
    {
        string action = arg("action").Trim().ToLowerInvariant(), id = arg("panel").Trim();
        if (DashPanels.TypeOf(id) is not { } type) return ("No panel with that id. Call dashboard_list.", true);
        int place = int.TryParse(arg("place"), out var n) ? Math.Clamp(n, 1, 99) : 0;
        var c = new AgentChange { Session = session, Kind = "panel", Target = id };
        var name = Name(id);
        if (action == "add")
        {
            if (!DashPanels.Shown(type)) action = "show"; // the first of its kind is already there, just not shown
            else
            {
                id = DashPanels.NewId(type);
                if (!DashPanels.Add(id, type)) return ($"There can only be one {Kinds[type].Name} panel, or there are already too many panels.", true);
                DashPanels.Place(id, true, place);
                (c.Target, c.What, c.After) = (id, $"Added another {Kinds[type].Name} panel", DashPanels.Capture(id));
                return Said(c, $" Its id is {id}; set its options next.");
            }
        }
        c.Before = DashPanels.Capture(id);
        switch (action)
        {
            case "show":
                if (DashPanels.Shown(id) && place == 0) return ($"{name} is already on the dashboard.", false);
                DashPanels.Place(id, true, place);
                c.What = $"Added {name} to the dashboard";
                break;
            case "move":
                if (!DashPanels.Shown(id) || place == 0) return ("Give a panel that's on the dashboard, and place (from 1).", true);
                DashPanels.Place(id, true, place);
                c.What = $"Moved {name}";
                break;
            case "hide" or "remove":
                if (!DashPanels.Shown(id) && action == "hide") return ($"{name} isn't on the dashboard.", false);
                if (DashPanels.Types.Contains(id)) DashPanels.Place(id, false);
                else { DashPanels.Remove(id); DashPanels.Told(); }
                c.What = $"Took {name} off the dashboard";
                break;
            case "set":
                string key = arg("option").Trim(), value = arg("value");
                if (!(key == "text" ? DashPanels.SetNote(id, value) : DashPanels.Set(id, key, key == "label" || key is "title" or "name" ? value.Trim() : value.Trim().Replace(", ", ","))))
                    return ($"{type} has no option \"{key}\" that can be \"{(value.Length > 60 ? value[..60] + "…" : value)}\". {Options(type)}; any panel: label, size, tall.", true);
                DashPanels.Told();
                c.What = key switch { "text" => $"Wrote in {name}", "label" => $"Renamed {name}", _ => $"Changed what {name} shows" };
                break;
            default: return ("action must be show, hide, add, remove, move or set.", true);
        }
        c.After = DashPanels.Capture(id);
        if (JsonNode.DeepEquals(c.Before, c.After)) return ("It's already like that.", false);
        return Said(c, action != "set" && !DashPanels.Shown(id) ? "" : DashPanels.Shown(id) ? "" : " It isn't on the dashboard at the moment; use show to add it.");
    }

    // ------------------------------------------------------------ to-dos

    static (string, bool) Todo(Func<string, string> arg, string session)
    {
        string action = arg("action").Trim().ToLowerInvariant(), item = arg("item").Trim();
        var items = DashPanels.Todos();
        string Show() => items.Count == 0 ? "The list is empty." : string.Join("\n", items.Select(t => $"[{(t.Done ? "x" : " ")}] {t.Text}"));
        if (action is "" or "list") return (Show(), false);
        if (item.Length is 0 or > 500) return ("Give the item's text.", true);
        var before = JsonSerializer.SerializeToNode(items);
        string what;
        if (action == "add") { items.Add(new TodoWidget.TodoItem { Text = item }); what = $"Added “{item}” to your to-dos"; }
        else
        {
            var hits = items.Where(t => t.Text.Equals(item, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) hits = items.Where(t => t.Text.Contains(item, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) return ("That isn't on the list:\n" + Show(), true);
            if (hits.Select(h => h.Text).Distinct().Count() > 1) return ("Which one?\n" + string.Join("\n", hits.Select(h => "- " + h.Text)), true);
            var t = action == "done" ? hits.FirstOrDefault(h => !h.Done) ?? hits[0] : action == "undone" ? hits.FirstOrDefault(h => h.Done) ?? hits[0] : hits[0];
            switch (action)
            {
                case "done" when t.Done: return ("It's already ticked.", false);
                case "undone" when !t.Done: return ("It isn't ticked.", false);
                case "done": t.Done = true; what = $"Ticked off “{t.Text}”"; break;
                case "undone": t.Done = false; what = $"Unticked “{t.Text}”"; break;
                case "remove": items.Remove(t); what = $"Removed “{t.Text}” from your to-dos"; break;
                case "edit" when arg("text").Trim() is { Length: > 0 and <= 500 } text: what = $"Changed “{t.Text}” to “{text}” in your to-dos"; t.Text = text; break;
                default: return ("action must be list, add, done, undone, edit (with text) or remove.", true);
            }
        }
        DashPanels.SaveTodos(items);
        return Said(new() { Session = session, Kind = "todo", What = what, Before = before, After = JsonSerializer.SerializeToNode(items) });
    }

    // ------------------------------------------------------------ modules

    /// <summary>Shows exactly what would be sent to a module, for a dashboard question, and asks.</summary>
    public static bool AskModule(ModuleHost h, string method, string path, string body)
    {
        var shown = body;
        try { if (body.Length is > 0 and < 100_000) shown = JsonNode.Parse(body)?.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? body; } catch (JsonException) { }
        var text = new TextBox
        {
            Text = $"{method} {WebUtility.UrlDecode(path)}" + (shown.Length > 0 ? "\n\n" + (shown.Length > 20_000 ? shown[..20_000] + "\n…" : shown) : ""), IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 12.5, Margin = new Thickness(0, 14, 0, 0),
        };
        text.SetResourceReference(Control.FontFamilyProperty, "MonoFont");
        var owner = Application.Current.MainWindow;
        (owner as MainWindow)?.Summon();
        return HubDialog.Form(owner, $"Let Claude change something in {h.Entry.Name}?",
            ModuleSnapshots.WhyNot(h) is { } no ? $"This is what it will send. It can't be undone: {char.ToLowerInvariant(no[0])}{no[1..]}" : "This is what it will send. You can undo it afterwards.", text, "Allow");
    }
}
