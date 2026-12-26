using System.IO;
using System.Text.Json;
using Orpheus.Modules;

namespace Orpheus.Services.Notes;

/// <summary>
/// How modules send notes to Orpheus. Each module gets its own drop folder (HUB_NOTES_INBOX) and writes one JSON file
/// per note there; Orpheus picks it up within a second, files it, and deletes the request. The module's identity comes
/// from the folder, so a note always says which module wrote it. Modules may also read the notes folder (HUB_NOTES_DIR),
/// for example to see what's already known about a topic. Inside an Obsidian vault, that is Orpheus's folder in it.
///
/// Request (UTF-8 JSON, written to a .tmp name then renamed to .json):
///   {"action": "append", "topic": "Career", "title": "Goals for 2027", "markdown": "…", "tags": ["goals"], "date": "2026-12-07"}
///   {"action": "create", "title": "Lisbon trip", "folder": "Trips", "markdown": "…", "tags": ["trip", "portugal"]}
/// "append" adds an entry to the note named by "topic" (a title or a path like "Topics/Career.md"), creating it in
/// "folder" (default Topics) if needed; no topic = the Inbox. "create" always makes a new note.
/// </summary>
public static class NotesInbox
{
    public const string InboxEnvVar = "HUB_NOTES_INBOX";
    public const string FolderEnvVar = "HUB_NOTES_DIR";
    const int MaxBytes = 1024 * 1024;

    static FileSystemWatcher? _watcher;
    static readonly object Gate = new();

    public static string Root => Path.Combine(ConfigService.LocalDataDir, "notes-inbox");

    /// <summary>The drop folder for one module (created on demand).</summary>
    public static string DirFor(string moduleId)
    {
        var d = Path.Combine(Root, moduleId);
        Directory.CreateDirectory(d);
        return d;
    }

    public static void Start()
    {
        Directory.CreateDirectory(Root);
        try
        {
            _watcher = new FileSystemWatcher(Root, "*.json") { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite };
            _watcher.Created += (_, e) => Later(e.FullPath);
            _watcher.Renamed += (_, e) => Later(e.FullPath);
            _watcher.Changed += (_, e) => Later(e.FullPath);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException) { }
        // Requests written while Orpheus was closed.
        _ = Task.Run(() =>
        {
            foreach (var f in Directory.EnumerateFiles(Root, "*.json", SearchOption.AllDirectories)) Process(f);
        });
    }

    static void Later(string path) => _ = Task.Run(async () => { await Task.Delay(300); Process(path); });

    /// <summary>Files one request. Returns the note's path, or null if it failed (the request is kept as .failed with the reason).</summary>
    public static string? Process(string path)
    {
        lock (Gate)
        {
            if (!File.Exists(path) || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return null;
            var moduleId = Path.GetFileName(Path.GetDirectoryName(path)) ?? "";
            string text;
            try
            {
                if (new FileInfo(path).Length > MaxBytes) { Fail(path, moduleId, "The request is over 1 MB."); return null; }
                text = ReadWithRetry(path);
            }
            catch (IOException) { return null; } // still being written: the next event or start-up picks it up

            if (ConfigService.Current.Modules.All(m => !string.Equals(m.Id, moduleId, StringComparison.OrdinalIgnoreCase)))
            {
                Fail(path, moduleId, "No module with this folder's name is in Orpheus.");
                return null;
            }
            try
            {
                var rel = Apply(text, moduleId.ToLowerInvariant());
                File.Delete(path);
                return rel;
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                Fail(path, moduleId, ex.Message);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Fail(path, moduleId, "Couldn't write the note: " + ex.Message);
                return null;
            }
        }
    }

    /// <summary>Applies one request (also used by tests). Returns the note's path.</summary>
    public static string Apply(string json, string source)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) throw new InvalidOperationException("The request must be a JSON object.");
        string S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        var tags = r.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array
            ? t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToList()
            : new List<string>();
        var markdown = S("markdown");
        if (markdown.Length == 0 && S("text") is { Length: > 0 } plain) markdown = plain;
        if (markdown.Trim().Length == 0) throw new InvalidOperationException("The note has no text (\"markdown\").");
        DateTime? date = DateTime.TryParse(S("date"), out var d) ? d : null;

        return S("action").ToLowerInvariant() switch
        {
            "" or "append" => NotesStore.Append(S("topic").Length > 0 ? S("topic") : S("path"), S("title"), markdown, tags, source, date,
                S("folder").Length > 0 ? S("folder") : null),
            "create" => NotesStore.Create(S("title"), S("folder").Length > 0 ? S("folder") : "", markdown, tags, source),
            var a => throw new InvalidOperationException($"Unknown action \"{a}\" (use append or create)."),
        };
    }

    static string ReadWithRetry(string path)
    {
        for (int i = 0; ; i++)
        {
            try { return File.ReadAllText(path); }
            catch (IOException) when (i < 5) { Thread.Sleep(150); }
        }
    }

    static void Fail(string path, string moduleId, string reason)
    {
        try
        {
            var failed = path + ".failed";
            File.Move(path, failed, overwrite: true);
            File.WriteAllText(failed + ".txt", reason);
        }
        catch (IOException) { }
        var name = ConfigService.Current.Modules.FirstOrDefault(m => string.Equals(m.Id, moduleId, StringComparison.OrdinalIgnoreCase))?.Name ?? moduleId;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            NotificationCenter.Post($"A note from {name} couldn't be saved", reason, popup: false, moduleId: moduleId, source: "Notes"));
    }
}
