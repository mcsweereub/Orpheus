using System.Globalization;
using System.IO;
using System.Text;
using Orpheus.Modules;

namespace Orpheus.Services.Notes;

public sealed record NoteInfo(string Path, string Title, string Folder, List<string> Tags, List<string> Sources,
    DateTime Created, DateTime Updated, long Size, string Version);

public sealed record SearchHit(string Path, string Title, string Snippet);

public sealed class NoteConflictException(string message) : Exception(message);

/// <summary>
/// The notes folder: one Markdown file per note, in subfolders (Topics, Trips, Ideas, or your own).
/// Paths given to and returned from here are relative to the notes folder, with forward slashes ("Topics/Career.md").
/// The folder may also be an Obsidian vault (<see cref="NotesVault"/>): files are edited by both, so every write here
/// reads the file fresh and changes as little of it as it can.
/// </summary>
public static class NotesStore
{
    public static readonly string[] DefaultFolders = ["Topics", "Trips", "Ideas"];
    public static string InboxPath => Under("Inbox.md");
    const int MaxNotes = 5000;

    static readonly object Gate = new();
    static FileSystemWatcher? _watcher;
    static Timer? _debounce;
    static string _watching = "";
    static string? _said;

    /// <summary>Something in the notes folder changed (a save here, a module's note, an edit in another program).</summary>
    public static event Action? Changed;

    public static string Folder
    {
        get
        {
            var f = ConfigService.Current.Notes.Folder;
#if DEBUG
            // A test copy with no folder set never falls back to your real notes.
            if (string.IsNullOrWhiteSpace(f) && ConfigService.IsScratch) return Path.Combine(ConfigService.DataDir, "notes");
#endif
            return string.IsNullOrWhiteSpace(f)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Notes")
                : f;
        }
    }

    /// <summary>Inside an existing vault, the folder that module and Claude notes go into ("" = the top).</summary>
    public static string Subfolder => CleanFolder(ConfigService.Current.Notes.Subfolder);

    /// <summary>Where Orpheus's own notes live: what modules are given as HUB_NOTES_DIR.</summary>
    public static string Home => Subfolder.Length == 0 ? Folder : Path.Combine(Folder, Subfolder.Replace('/', Path.DirectorySeparatorChar));

    static bool IsUnder(string rel) => Subfolder.Length == 0 || rel.StartsWith(Subfolder + "/", StringComparison.OrdinalIgnoreCase);

    /// <summary>A path or folder moved into <see cref="Subfolder"/>, unless it's there already.</summary>
    static string Under(string rel) => Subfolder.Length == 0 || string.Equals(rel, Subfolder, StringComparison.OrdinalIgnoreCase) || IsUnder(rel)
        ? rel : rel.Length == 0 ? Subfolder : Subfolder + "/" + rel;

    /// <summary>Creates the folder (with Topics, Trips, Ideas and an Inbox note) if needed and watches it for changes.</summary>
    public static void Start()
    {
        // Start runs again each time the Notes page opens: say the same thing about the move only once.
        if (NotesVault.MigrateMirror() is { } moved && moved != _said && System.Windows.Application.Current is { } app && (_said = moved) != null)
            app.Dispatcher.BeginInvoke(() => NotificationCenter.Post("Notes and Obsidian", moved, popup: false, source: "Notes"));
        var root = Folder;
        Directory.CreateDirectory(root);
        foreach (var d in DefaultFolders) Directory.CreateDirectory(Path.Combine(Home, d));
        if (!File.Exists(Resolve(InboxPath)))
            WriteFile(InboxPath, new NoteFile
            {
                Title = "Inbox",
                Body = "Notes that didn't say where they belong land here. Move each one to a topic when you have a moment.\n",
                Sources = { "orpheus" },
            }.Serialize());
        Watch(root);
    }

    static void Watch(string root)
    {
        if (_watching == root && _watcher != null) return;
        _watcher?.Dispose();
        _watching = root;
        try
        {
            _watcher = new FileSystemWatcher(root, "*.md") { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.DirectoryName };
            FileSystemEventHandler h = (_, _) => Poke();
            _watcher.Changed += h; _watcher.Created += h; _watcher.Deleted += h;
            _watcher.Renamed += (_, _) => Poke();
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { _watcher = null; }
    }

    /// <summary>Several file events arrive for one save; tell listeners once, a moment later.</summary>
    static void Poke()
    {
        _debounce?.Dispose();
        _debounce = new Timer(_ => Changed?.Invoke(), null, 350, Timeout.Infinite);
    }

    /// <summary>After the folder is changed in Settings.</summary>
    public static void Restart()
    {
        _watching = "";
        Start();
        Poke();
    }

    // ------------------------------------------------------------ paths

    /// <summary>Full path for a relative note path, refusing anything outside the notes folder or not a .md file.</summary>
    public static string Resolve(string rel)
    {
        rel = (rel ?? "").Replace('\\', '/').Trim().TrimStart('/');
        if (rel.Length == 0 || !rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || rel.Split('/').Any(p => p is "" or "." or ".."))
            throw new ArgumentException("Not a note path.");
        var root = Path.GetFullPath(Folder);
        var full = Path.GetFullPath(Path.Combine(root, rel));
        if (!full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Not a note path.");
        return full;
    }

    static string Relative(string full) =>
        Path.GetRelativePath(Path.GetFullPath(Folder), full).Replace('\\', '/');

    /// <summary>A folder name relative to the notes folder ("" = the top), cleaned of anything unsafe.</summary>
    public static string CleanFolder(string? folder)
    {
        var parts = (folder ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(SafeName).Where(p => p.Length > 0 && !p.StartsWith('.'));
        return string.Join('/', parts);
    }

    static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
        { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3" };

    /// <summary>Characters Windows won't allow in a file name, plus those Obsidian links treat specially.</summary>
    static readonly HashSet<char> BadNameChars = Path.GetInvalidFileNameChars().Concat(['#', '^', '[', ']', '|']).ToHashSet();

    /// <summary>A title made safe as a file name (Obsidian shows the file name, so keep it readable).</summary>
    public static string SafeName(string title)
    {
        var sb = new StringBuilder();
        foreach (var ch in title.Trim()) sb.Append(BadNameChars.Contains(ch) || char.IsControl(ch) ? ' ' : ch);
        var name = string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');
        if (name.Length > 100) name = name[..100].TrimEnd('.', ' ');
        if (Reserved.Contains(name)) name += "_";
        return name;
    }

    static string UniquePath(string folder, string title, string? except = null)
    {
        var name = SafeName(title);
        if (name.Length == 0) name = "Untitled";
        var rel = (folder.Length > 0 ? folder + "/" : "") + name + ".md";
        for (int n = 2; File.Exists(Resolve(rel)) && !string.Equals(rel, except, StringComparison.OrdinalIgnoreCase); n++)
            rel = (folder.Length > 0 ? folder + "/" : "") + $"{name} {n}.md";
        return rel;
    }

    public static string VersionOf(string full)
    {
        var fi = new FileInfo(full);
        return fi.Exists ? $"{fi.LastWriteTimeUtc.Ticks:x}-{fi.Length:x}" : "";
    }

    // ------------------------------------------------------------ reading

    /// <summary>
    /// Each note's details as last read, by full path. List() runs on every change, every Find and every Claude or
    /// module request, so only files whose version (write time and size) changed are read and parsed again.
    /// </summary>
    static readonly Dictionary<string, NoteInfo> InfoCache = new(StringComparer.OrdinalIgnoreCase);

    public static List<NoteInfo> List()
    {
        var root = Folder;
        if (!Directory.Exists(root)) return new();
        var list = new List<NoteInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (InfoCache)
        {
            foreach (var full in EnumerateNotes(root).Take(MaxNotes))
            {
                try
                {
                    var fi = new FileInfo(full);
                    var version = $"{fi.LastWriteTimeUtc.Ticks:x}-{fi.Length:x}";
                    seen.Add(full);
                    if (!InfoCache.TryGetValue(full, out var info) || info.Version != version)
                    {
                        var note = NoteFile.Load(full);
                        var rel = Relative(full);
                        info = new NoteInfo(rel, note.Title, FolderOf(rel), note.Tags, note.Sources, note.Created, note.Updated, fi.Length, version);
                        InfoCache[full] = info;
                    }
                    list.Add(info);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            // Forget deleted and renamed notes (and everything from a previous notes folder).
            foreach (var gone in InfoCache.Keys.Where(k => !seen.Contains(k)).ToList()) InfoCache.Remove(gone);
        }
        return list.OrderByDescending(n => n.Updated).ToList();
    }

    /// <summary>Folders in the notes folder (Topics, Trips, ...), including empty ones.</summary>
    public static List<string> Folders()
    {
        var root = Folder;
        if (!Directory.Exists(root)) return new();
        return Directory.EnumerateDirectories(root, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4 })
            .Select(Relative).Where(r => !r.Split('/').Any(p => p.StartsWith('.')))
            .OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// Every note file, skipping hidden folders and files (".obsidian", ".trash" and the like). Orpheus's own come
    /// first, so a very large vault can't push them past <see cref="MaxNotes"/>.
    /// </summary>
    static IEnumerable<string> EnumerateNotes(string root)
    {
        var full = Path.GetFullPath(root);
        IEnumerable<string> In(string dir) => !Directory.Exists(dir) ? []
            : Directory.EnumerateFiles(dir, "*.md", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 12, IgnoreInaccessible = true })
                .Where(f => !Path.GetRelativePath(full, f).Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.')));
        if (Subfolder.Length == 0) return In(full);
        var own = Path.GetFullPath(Home) + Path.DirectorySeparatorChar;
        return In(Path.GetFullPath(Home)).Concat(In(full).Where(f => !f.StartsWith(own, StringComparison.OrdinalIgnoreCase)));
    }

    static string FolderOf(string rel) => rel.Contains('/') ? rel[..rel.LastIndexOf('/')] : "";

    public static (NoteFile Note, string Version) Read(string rel)
    {
        var full = Resolve(rel);
        if (!File.Exists(full)) throw new FileNotFoundException("That note doesn't exist any more.");
        return (NoteFile.Load(full), VersionOf(full));
    }

    public static bool Exists(string rel)
    {
        try { return File.Exists(Resolve(rel)); } catch (ArgumentException) { return false; }
    }

    /// <summary>
    /// Finds a note by path or title (case-insensitive), e.g. what Claude or a module calls "Career". Orpheus's own
    /// notes come first; with <paramref name="ownOnly"/> the rest of a vault isn't looked at.
    /// </summary>
    public static string? Find(string pathOrTitle, bool ownOnly = false)
    {
        var q = (pathOrTitle ?? "").Trim().Replace('\\', '/');
        if (q.Length == 0) return null;
        if (q.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            if (!ownOnly && Exists(q)) return q;
            if (Exists(Under(q))) return Under(q);
        }
        var all = List().Where(n => !ownOnly || IsUnder(n.Path)).OrderBy(n => IsUnder(n.Path) ? 0 : 1).ToList();
        return all.FirstOrDefault(n => string.Equals(n.Title, q, StringComparison.OrdinalIgnoreCase))?.Path
            ?? all.FirstOrDefault(n => string.Equals(Path.GetFileNameWithoutExtension(n.Path), SafeName(q), StringComparison.OrdinalIgnoreCase))?.Path;
    }

    public static List<SearchHit> Search(string query, int max = 50)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return new();
        var hits = new List<(SearchHit Hit, int Score)>();
        foreach (var full in EnumerateNotes(Folder).Take(MaxNotes))
        {
            NoteFile note;
            try { note = NoteFile.Load(full); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var hay = note.Title + "\n" + string.Join(' ', note.Tags.Select(t => "#" + t)) + "\n" + note.Body;
            if (!words.All(w => hay.Contains(w, StringComparison.OrdinalIgnoreCase))) continue;
            int score = words.Sum(w => (note.Title.Contains(w, StringComparison.OrdinalIgnoreCase) ? 10 : 0)
                + (note.Tags.Any(t => t.Contains(w.TrimStart('#'), StringComparison.OrdinalIgnoreCase)) ? 5 : 0));
            hits.Add((new SearchHit(Relative(full), note.Title, Snippet(note.Body, words[0])), score));
        }
        return hits.OrderByDescending(h => h.Score).Select(h => h.Hit).Take(max).ToList();
    }

    static string Snippet(string body, string word)
    {
        int i = body.IndexOf(word, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return body.Length > 140 ? body[..140].Trim() + "…" : body.Trim();
        int start = Math.Max(0, i - 60), end = Math.Min(body.Length, i + word.Length + 80);
        return (start > 0 ? "…" : "") + body[start..end].Replace('\n', ' ').Trim() + (end < body.Length ? "…" : "");
    }

    // ------------------------------------------------------------ writing

    static void WriteFile(string rel, string content)
    {
        var full = Resolve(rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        // Replace keeps the file's creation date; some drives can't, and a plain move does there.
        if (File.Exists(full))
        {
            try { File.Replace(tmp, full, null); return; }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or UnauthorizedAccessException) { }
        }
        File.Move(tmp, full, overwrite: true);
    }

    // For undoing: whole files, exactly as they were.
    internal static string ReadText(string rel) => File.ReadAllText(Resolve(rel));
    internal static void WriteText(string rel, string content) { lock (Gate) WriteFile(rel, content); }
    /// <summary>A second version beside a note, named after what it is. Returns its path.</summary>
    internal static string WriteCopy(string rel, string content, string what)
    {
        lock (Gate)
        {
            var note = NoteFile.Parse(content, Path.GetFileNameWithoutExtension(rel));
            note.Title += $" ({what})";
            var path = UniquePath(FolderOf(rel), note.Title);
            WriteFile(path, note.Serialize());
            return path;
        }
    }
    /// <summary>Takes away a note's old name when it goes back to another.</summary>
    internal static void Drop(string rel)
    {
        lock (Gate) File.Delete(Resolve(rel));
    }

    /// <summary>A new note. Returns its path. Modules' and Claude's go into <see cref="Subfolder"/>.</summary>
    public static string Create(string title, string? folder, string body, IEnumerable<string>? tags, string source)
    {
        lock (Gate)
        {
            title = string.IsNullOrWhiteSpace(title) ? "Untitled" : title.Trim();
            var dir = CleanFolder(folder);
            var rel = UniquePath(source == "you" ? dir : Under(dir), title);
            var note = new NoteFile { Title = TitleFor(title, rel), Body = body ?? "" };
            note.Tags.AddRange(CleanTags(tags));
            if (source.Length > 0) note.Sources.Add(source);
            WriteFile(rel, note.Serialize());
            return rel;
        }
    }

    /// <summary>The title, or the file's name where that had to differ ("Plan 2"), since the file name is what counts.</summary>
    static string TitleFor(string title, string rel)
    {
        var name = Path.GetFileNameWithoutExtension(rel);
        return string.Equals(name, SafeName(title), StringComparison.Ordinal) ? title : name;
    }

    /// <summary>
    /// Saves an edit. A changed title renames the file and a changed folder moves it; otherwise its name is left alone,
    /// whatever it was renamed to elsewhere. A null <paramref name="tags"/> or <paramref name="body"/> keeps what's
    /// there. <paramref name="loadedBody"/> is the editor's version of the body before typing, so that only the lines
    /// changed since are written. Throws <see cref="NoteConflictException"/> if the file changed since
    /// <paramref name="version"/> (a module added to it, say).
    /// </summary>
    public static (string Path, string Version, DateTime Updated) Save(string rel, string version, string title, string? folder,
        IEnumerable<string>? tags, string? body, bool force = false, string source = "you", string? loadedBody = null)
    {
        lock (Gate)
        {
            var full = Resolve(rel);
            if (!File.Exists(full)) throw new FileNotFoundException("That note doesn't exist any more.");
            if (!force && version.Length > 0 && VersionOf(full) != version)
                throw new NoteConflictException("This note changed while you were editing it.");
            var note = NoteFile.Load(full);

            bool renamed = !string.IsNullOrWhiteSpace(title) && title.Trim() != note.Title.Trim();
            if (renamed) note.Title = title.Trim();
            bool edited = renamed;
            if (tags != null)
            {
                // Tags the note already has are kept exactly; only new ones are tidied.
                var next = tags.Select(t => note.Tags.Contains(t) ? t : NoteFile.CleanTag(t)).Where(t => t.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (!next.SequenceEqual(note.Tags)) { note.Tags = next; edited = true; }
            }
            if (body != null)
            {
                var next = (loadedBody != null ? NotesMerge.Apply(note.Body, loadedBody, body) : body).Replace("\r\n", "\n");
                if (next.Trim('\n', ' ') != note.Body.Trim('\n', ' ')) { note.Body = next.Trim('\n'); edited = true; }
            }

            // Only a folder that's really different is cleaned: a vault may have names Orpheus wouldn't make.
            var newFolder = folder == null || folder == FolderOf(rel) ? FolderOf(rel) : CleanFolder(folder);
            var target = rel;
            if (renamed && SafeName(note.Title).Length > 0) target = UniquePath(newFolder, note.Title, rel);
            else if (newFolder != FolderOf(rel)) target = UniquePath(newFolder, Path.GetFileNameWithoutExtension(rel), rel);
            bool moved = target != rel;

            if (edited)
            {
                if (renamed && moved) note.Title = TitleFor(note.Title, target);
                note.Updated = DateTime.UtcNow;
                // "you" isn't worth giving a plain Obsidian file a header for.
                if ((note.HasHeader || source != "you") && !note.Sources.Contains(source, StringComparer.OrdinalIgnoreCase)) note.Sources.Add(source);
                WriteFile(rel, note.Serialize());
            }
            if (moved)
            {
                var to = Resolve(target);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(full, to); // also a change of capitals only
            }
            var newFull = Resolve(target);
            return (target, VersionOf(newFull), edited ? DateTime.UtcNow : note.Updated);
        }
    }

    /// <summary>
    /// Adds an entry to a growing note: a heading, a line with the date, where it came from and its tags, then the text.
    /// <paramref name="target"/> is a note's path or title; a title that doesn't exist yet becomes a new note in
    /// <paramref name="folderForNew"/> (Topics by default). Empty target = the Inbox. Returns the note's path.
    /// Modules only reach notes in <see cref="Subfolder"/>, so a title can't land in your own vault notes.
    /// </summary>
    public static string Append(string? target, string? entryTitle, string markdown, IEnumerable<string>? tags, string source,
        DateTime? date = null, string? folderForNew = null)
    {
        lock (Gate)
        {
            var when = (date ?? DateTime.Now).Date;
            var entryTags = CleanTags(tags).ToList();
            string rel;
            if (string.IsNullOrWhiteSpace(target))
            {
                if (!Exists(InboxPath)) Start();
                rel = InboxPath;
            }
            else rel = Find(target, ownOnly: source is not ("claude" or "you")) ?? "";

            var isNew = rel.Length == 0;
            if (isNew) rel = UniquePath(Under(CleanFolder(folderForNew ?? "Topics")), target!.Trim());

            // Obsidian may save while we're at it: if the file moved on, read it again.
            for (int attempt = 1; ; attempt++)
            {
                var version = isNew ? "" : VersionOf(Resolve(rel));
                var note = isNew ? new NoteFile { Title = TitleFor(target!.Trim(), rel) } : NoteFile.Load(Resolve(rel));

                var sb = new StringBuilder(note.Body.TrimEnd('\n', ' '));
                if (sb.Length > 0) sb.Append("\n\n");
                var heading = string.IsNullOrWhiteSpace(entryTitle) ? when.ToString("d MMMM yyyy", CultureInfo.GetCultureInfo("en-GB")) : entryTitle.Trim().Replace('\n', ' ');
                sb.Append("## ").Append(heading).Append('\n');
                sb.Append('*').Append(when.ToString("d MMM yyyy", CultureInfo.GetCultureInfo("en-GB"))).Append(" · ").Append(SourceLabel(source)).Append('*');
                foreach (var t in entryTags) sb.Append(" #").Append(t);
                sb.Append("\n\n").Append((markdown ?? "").Trim()).Append('\n');
                note.Body = sb.ToString();
                foreach (var t in entryTags) if (!note.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)) note.Tags.Add(t);
                if (source.Length > 0 && !note.Sources.Contains(source, StringComparer.OrdinalIgnoreCase)) note.Sources.Add(source);
                note.Updated = DateTime.UtcNow;
                if (!isNew && attempt < 3 && VersionOf(Resolve(rel)) != version) continue;
                WriteFile(rel, note.Serialize());
                return rel;
            }
        }
    }

    /// <summary>Moves a note to the Recycle Bin (so a mistake can be undone).</summary>
    public static void Delete(string rel)
    {
        lock (Gate)
        {
            var full = Resolve(rel);
            if (!File.Exists(full)) return;
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(full, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
    }

    public static void CreateFolder(string folder)
    {
        var f = CleanFolder(folder);
        if (f.Length == 0) throw new ArgumentException("Give the folder a name.");
        Directory.CreateDirectory(Path.Combine(Folder, f.Replace('/', Path.DirectorySeparatorChar)));
        Poke();
    }

    static IEnumerable<string> CleanTags(IEnumerable<string>? tags) =>
        (tags ?? []).Select(NoteFile.CleanTag).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>"interview" → "Interview" (the module's name in Orpheus); "you" and "claude" read naturally.</summary>
    public static string SourceLabel(string source) => source.ToLowerInvariant() switch
    {
        "" or "you" => "you",
        "claude" => "Claude",
        "orpheus" or "myhub" => "Orpheus",
        _ => ConfigService.Current.Modules.FirstOrDefault(m => string.Equals(m.Id, source, StringComparison.OrdinalIgnoreCase))?.Name ?? source,
    };
}
