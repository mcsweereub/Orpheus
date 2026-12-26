using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using Orpheus.Helpers;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Services.Notes;

namespace Orpheus.Agent;

/// <summary>One thing Claude changed, with how it was before and after.</summary>
public sealed class AgentChange
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public DateTime At { get; set; } = DateTime.Now;
    /// <summary>The conversation that did it ("claude:…").</summary>
    public string Session { get; set; } = "";
    /// <summary>note, panel, todo, light or module.</summary>
    public string Kind { get; set; } = "";
    /// <summary>Which one: a note's path, a panel's, light's or module's id.</summary>
    public string Target { get; set; } = "";
    /// <summary>In words, e.g. "Added “milk” to your to-dos".</summary>
    public string What { get; set; } = "";
    public JsonNode? Before { get; set; }
    public JsonNode? After { get; set; }
    public DateTime? UndoneAt { get; set; }
    /// <summary>Undone along with this earlier change to the same module.</summary>
    public string? With { get; set; }
    /// <summary>Why it can't be undone.</summary>
    public string? Stuck { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public bool Undone => UndoneAt != null;
    [System.Text.Json.Serialization.JsonIgnore] public bool Can => Stuck == null;
}

/// <summary>
/// What Claude has changed through Orpheus's tools, newest last, so any of it can be undone and put back. Kept for 30 days
/// on this PC only. Undoing never overwrites something you've changed since: your version stays. UI thread only.
/// </summary>
public static class AgentJournal
{
    const int Most = 100, MostCopies = 25;
    static readonly TimeSpan Age = TimeSpan.FromDays(30);
    static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    static string Folder => Path.Combine(ConfigService.LocalDataDir, "undo");
    static string FilePath => Path.Combine(Folder, "changes.json");
    static List<AgentChange>? _all;

    /// <summary>A change was made, undone or put back.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<AgentChange> All => List;
    static List<AgentChange> List => _all ??= Load();
    public static AgentChange? Find(string id) => List.FirstOrDefault(c => c.Id == id);

    static List<AgentChange> Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<AgentChange>>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    static void Save()
    {
        foreach (var old in List.Where((c, i) => i < List.Count - Most || DateTime.Now - c.At > Age).ToList())
        {
            List.Remove(old);
            ModuleSnapshots.Clear(CopyFolder(old.Id));
        }
        foreach (var c in List.Where(c => c.Kind == "module" && c.Can).SkipLast(MostCopies))
        {
            c.Stuck = "The copy from before it has been cleared to save space.";
            ModuleSnapshots.Clear(CopyFolder(c.Id));
        }
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(List, Json));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Changed?.Invoke();
    }

    /// <summary>The notes folder moved up to a vault: kept note paths now start with the folder they were copied into.</summary>
    internal static void RebaseNotes(string subfolder)
    {
        if (subfolder.Length == 0 || !List.Any(c => c.Kind == "note")) return;
        foreach (var c in List.Where(c => c.Kind == "note"))
        {
            c.Target = subfolder + "/" + c.Target;
            foreach (var state in new[] { c.Before, c.After })
                if (state?["path"] is { } path) state["path"] = subfolder + "/" + (string?)path;
        }
        Save();
    }

    public static AgentChange Add(AgentChange c)
    {
        List.Add(c);
        Save();
        return c;
    }

    internal static string CopyFolder(string id) => Path.Combine(Folder, string.Concat(id.Where(char.IsAsciiLetterOrDigit)));
    internal static string Before(string id) => Path.Combine(CopyFolder(id), "before");
    static string After(string id) => Path.Combine(CopyFolder(id), "after");

    /// <summary>Undoes a change, or puts an undone one back. Says what happened, in a sentence.</summary>
    public static async Task<(bool Ok, string Said)> Flip(string id, Window? owner, bool? undo = null)
    {
        if (Find(id) is not { } c) return (false, "That change is no longer kept.");
        if (c.With != null && Find(c.With) is { } first) c = first; // undone as part of an earlier one
        if (undo != null && undo == c.Undone) return (false, c.Undone ? "That's already undone." : "That hasn't been undone.");
        if (!c.Can) return (false, c.Stuck!);
        bool back = c.Undone; // put it back again
        (bool Ok, string Said) r;
        try
        {
            r = c.Kind switch
            {
                "note" => FlipNote(c, back),
                "panel" => FlipPanel(c, back),
                "todo" => FlipTodo(c, back),
                "light" => await FlipLight(c, back),
                "module" => await FlipModule(c, back, owner),
                _ => (false, "Orpheus doesn't know how to undo that."),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException) { r = (false, "That didn't work: " + ex.Message); }
        if (!r.Ok) return r;
        c.UndoneAt = back ? null : DateTime.Now;
        Save();
        return r;
    }

    // ------------------------------------------------------------ notes

    /// <summary>A note as it is now, or null if there isn't one.</summary>
    public static JsonNode? NoteState(string? path) => path != null && NotesStore.Exists(path) ? new JsonObject { ["path"] = path, ["text"] = NotesStore.ReadText(path) } : null;

    static (bool, string) FlipNote(AgentChange c, bool back)
    {
        var (from, to) = back ? (c.Before, c.After) : (c.After, c.Before);
        string? fromPath = (string?)from?["path"], fromText = (string?)from?["text"], toPath = (string?)to?["path"], toText = (string?)to?["text"];
        var now = (string?)NoteState(fromPath)?["text"];
        bool asLeft = now == fromText;

        if (to == null) // it didn't exist before
        {
            if (now == null) return (true, "The note is already gone.");
            if (!asLeft)
            {
                // Added to since: take out what Claude wrote and keep the rest.
                if (Merge(fromText!, "", now) is not { } rest || NoteFile.Parse(rest, "").Body.Trim().Length == 0) return (false, "You've changed that note since, so it was kept.");
                NotesStore.WriteText(fromPath!, rest);
                return (true, $"Took that out of {fromPath}; everything written since is kept.");
            }
            NotesStore.Delete(fromPath!);
            return (true, $"Moved {fromPath} to the Recycle Bin.");
        }
        if (now != null && !asLeft)
        {
            // Someone has edited it since. Take out just this change if it's still there in one piece, else keep both versions.
            if (Merge(fromText!, toText!, now) is { } merged)
            {
                NotesStore.WriteText(fromPath!, merged);
                return (true, $"{(back ? "Put back" : "Undid")} that part of {fromPath}; everything written since is kept.");
            }
            var copy = NotesStore.WriteCopy(toPath!, toText!, back ? "Claude's version" : "before Claude's change");
            return (true, $"{fromPath} has been edited since, so it was left alone and the {(back ? "other" : "earlier")} version is in {copy}.");
        }
        if (fromPath != null && now != null && !string.Equals(fromPath, toPath, StringComparison.OrdinalIgnoreCase)) NotesStore.Drop(fromPath);
        // Something else may have taken the name meanwhile.
        if ((now == null || !string.Equals(fromPath, toPath, StringComparison.OrdinalIgnoreCase)) && NotesStore.Exists(toPath!) && NotesStore.ReadText(toPath!) != toText)
            return (true, $"Another note has that name now, so it's back as {NotesStore.WriteCopy(toPath!, toText!, "restored")}.");
        NotesStore.WriteText(toPath!, toText!);
        return (true, $"{toPath} is back as it was{(back ? " after the change" : "")}.");
    }

    /// <summary>Swaps the lines that differ between two versions inside a third, if they're there exactly once. Null if not.</summary>
    internal static string? Merge(string from, string to, string now)
    {
        string[] Body(string t) { var n = NoteFile.Parse(t, ""); return n.Body.TrimEnd('\n').Split('\n'); }
        string[] a = Body(from), b = Body(to), c = Body(now);
        int head = 0, tail = 0;
        while (head < a.Length && head < b.Length && a[head] == b[head]) head++;
        while (tail < a.Length - head && tail < b.Length - head && a[^(tail + 1)] == b[^(tail + 1)]) tail++;
        var old = a[head..^tail];
        if (old.All(string.IsNullOrWhiteSpace)) return null; // nothing to find it by
        int at = -1;
        for (int i = 0; i + old.Length <= c.Length; i++)
            if (c.AsSpan(i, old.Length).SequenceEqual(old)) { if (at >= 0) return null; at = i; }
        if (at < 0) return null;
        var note = NoteFile.Parse(now, "");
        note.Body = string.Join('\n', c[..at].Concat(b[head..^tail]).Concat(c[(at + old.Length)..])).Trim('\n') + "\n";
        note.Updated = DateTime.UtcNow;
        return note.Serialize();
    }

    // ------------------------------------------------------------ dashboard panels

    static (bool, string) FlipPanel(AgentChange c, bool back)
    {
        var (from, to) = back ? (c.Before, c.After) : (c.After, c.Before);
        var extra = "";
        // Words you've typed in a quick note since are never lost.
        if ((string?)to?["text"] != (string?)from?["text"] && DashPanels.TypeOf(c.Target) != null && DashPanels.Text(c.Target) is { Length: > 0 } now && now != ((string?)from?["text"] ?? ""))
            extra = $" What you'd written there since is in {NotesStore.Create("Quick note, " + DateTime.Now.ToString("d MMM HH.mm"), "", now, null, "orpheus")}.";
        DashPanels.Put(c.Target, from, to);
        return (true, (back ? "Put back: " + c.What : "The dashboard is back as it was") + "." + extra);
    }

    // ------------------------------------------------------------ to-dos

    static (bool, string) FlipTodo(AgentChange c, bool back)
    {
        List<Widgets.TodoWidget.TodoItem> Items(JsonNode? n) => n.Deserialize<List<Widgets.TodoWidget.TodoItem>>() ?? new();
        var from = Items(back ? c.Before : c.After);
        var to = Items(back ? c.After : c.Before);
        var now = DashPanels.Todos();
        static bool Same(Widgets.TodoWidget.TodoItem a, Widgets.TodoWidget.TodoItem b) => a.Text == b.Text && a.Done == b.Done;
        // Only the items this change touched; anything you've added or ticked meanwhile stays.
        var gone = new List<Widgets.TodoWidget.TodoItem>(from);
        var wanted = new List<(Widgets.TodoWidget.TodoItem Item, int At)>();
        for (int i = 0; i < to.Count; i++)
            if (gone.FindIndex(x => Same(x, to[i])) is >= 0 and var j) gone.RemoveAt(j); else wanted.Add((to[i], i));
        int missed = 0;
        foreach (var g in gone)
        {
            int at = now.FindIndex(x => Same(x, g));
            if (at < 0) at = now.FindIndex(x => x.Text == g.Text);
            if (at < 0) { missed++; continue; }
            // An edit or a tick goes back in the same place.
            int w = wanted.FindIndex(x => x.Item.Text == g.Text);
            if (w < 0 && gone.Count == 1 && wanted.Count == 1) w = 0;
            if (w >= 0) { now[at] = wanted[w].Item; wanted.RemoveAt(w); } else now.RemoveAt(at);
        }
        foreach (var (item, at) in wanted) now.Insert(Math.Min(at, now.Count), item);
        DashPanels.SaveTodos(now);
        return (true, "Your to-do list is back as it was" + (missed > 0 ? ", apart from what you'd already removed." : ", with anything you've added since kept."));
    }

    // ------------------------------------------------------------ lights

    static async Task<(bool, string)> FlipLight(AgentChange c, bool back)
    {
        var state = (back ? c.After : c.Before) as JsonObject ?? new();
        var missed = await LightTools.Put(state);
        return missed.Count < state.Count
            ? (true, "The lights are back as they were" + (missed.Count > 0 ? $", apart from {string.Join(" and ", missed)}, which didn't answer." : "."))
            : (false, "The lights didn't answer.");
    }

    // ------------------------------------------------------------ modules

    static async Task<(bool, string)> FlipModule(AgentChange c, bool back, Window? owner)
    {
        if (ModuleManager.Find(c.Target) is not { } h) return (false, "That module isn't in Orpheus any more.");
        var name = h.Entry.Name;
        var later = List.Where(x => x != c && x.Kind == "module" && x.Target == c.Target && !x.Undone && x.At > (back ? c.UndoneAt : c.At)).ToList();
        if (back && List.Any(x => x != c && x.Kind == "module" && x.Target == c.Target && x.With == null && x.UndoneAt > c.UndoneAt))
            return (false, "Something else was undone in it after this. Put that one back first.");
        var since = (back ? c.UndoneAt : c.At) ?? c.At;
        var when = since.Date == DateTime.Today ? $"{since:HH:mm}" : $"{since:HH:mm 'on' d MMMM}";
        owner?.Activate();
        if (!HubDialog.Confirm(owner, back ? $"Put the change back in {name}?" : $"Undo this in {name}?",
                $"{c.What}\n\n{name}'s data goes back to how it was at {when}. Anything done in it since then goes too, by you or by Claude{(later.Count > 0 ? $" ({later.Count} more of Claude's changes)" : "")}. " +
                $"You can reverse this. Anything {name} did outside Orpheus, like sending something, can't be undone. It restarts if it's open.", back ? "Put it back" : "Undo"))
            return (false, "Nothing was changed.");
        if (await ModuleSnapshots.PutBack(h, back ? After(c.Id) : Before(c.Id), back ? Before(c.Id) : After(c.Id), owner) is { } problem) return (false, problem);
        if (back) foreach (var x in List.Where(x => x.With == c.Id)) { x.With = null; x.UndoneAt = null; }
        foreach (var x in later) if (back) x.Stuck = "It went when an earlier change was put back."; else { x.With = c.Id; x.UndoneAt = DateTime.Now; }
        DashData.Refresh(now: true);
        return (true, $"{name}'s data is back as it was at {when}.");
    }
}
