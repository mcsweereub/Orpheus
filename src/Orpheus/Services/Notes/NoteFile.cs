using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Orpheus.Services.Notes;

/// <summary>
/// One note: a Markdown file with an optional YAML front matter block. The file may also be edited in Obsidian, so
/// writing it back changes as little as possible: the front matter is kept line for line and only the values Orpheus
/// actually changed are rewritten. Comments, unknown keys, tag capitals, line endings and the body stay as they were.
/// </summary>
public sealed partial class NoteFile
{
    public string Title { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    /// <summary>Modules (or "you", "claude") that wrote to this note.</summary>
    public List<string> Sources { get; set; } = new();
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public DateTime Updated { get; set; } = DateTime.UtcNow;
    public string Body { get; set; } = "";

    /// <summary>One front matter entry: a key with its lines, or lines Orpheus never touches (Key = "").</summary>
    sealed class Entry(string key)
    {
        public string Key = key;
        public List<string> Lines = new();
    }

    /// <summary>False for a file (made in Obsidian, say) without front matter.</summary>
    public bool HasHeader => _hasHeader || !_fromFile;

    static readonly string[] Known = ["title", "tags", "sources", "created", "updated"];

    // What the file said when it was read, to tell what has changed since.
    bool _fromFile, _hasHeader, _crlf;
    readonly List<Entry> _entries = new();
    string _gap = "\n", _tail = "\n";
    string _title = "";
    List<string> _tags = new(), _sources = new();
    DateTime _created, _updated;

    /// <summary>Reads a note from disk. A missing or older "updated" gives way to the file's own modified time.</summary>
    public static NoteFile Load(string fullPath)
    {
        var text = File.ReadAllText(fullPath);
        var info = new FileInfo(fullPath);
        return Parse(text, Path.GetFileNameWithoutExtension(fullPath), info.LastWriteTimeUtc, info.CreationTimeUtc);
    }

    /// <param name="fileName">The file's name without ".md". It is the title unless the front matter title is the fuller
    /// form of it (with characters a file name can't have), so a rename made in another program wins.</param>
    public static NoteFile Parse(string text, string fileName, DateTime? modified = null, DateTime? fileCreated = null)
    {
        var note = new NoteFile { _fromFile = true, _crlf = text.Contains("\r\n", StringComparison.Ordinal) };
        text = text.Replace("\r\n", "\n");
        if (text.Length > 0 && text[0] == (char)0xFEFF) text = text[1..];

        string? headerTitle = null;
        DateTime? created = null, updated = null;
        if (HeaderRegex().Match(text) is { Success: true } header)
        {
            note._hasHeader = true;
            note.ReadHeader(header.Groups[1].Value, ref headerTitle, ref created, ref updated);
            text = text[header.Length..];
        }

        // The body, with the blank lines around it remembered so they can be put back.
        var start = text.Length - text.TrimStart('\n').Length;
        var end = text.TrimEnd('\n').Length;
        if (end <= start) { note._gap = note._hasHeader ? "\n" : ""; note._tail = ""; note.Body = ""; }
        else { note._gap = text[..start]; note._tail = text[end..]; note.Body = text[start..end]; }

        note.Title = fileName.Length == 0 ? headerTitle ?? ""
            : headerTitle != null && string.Equals(NotesStore.SafeName(headerTitle), fileName, StringComparison.Ordinal) ? headerTitle
            : fileName;
        var now = DateTime.UtcNow;
        note.Updated = updated is { } u && (modified == null || u >= modified) ? u : modified ?? now;
        note.Created = created ?? (fileCreated is { } c && c < note.Updated ? c : note.Updated);
        note.Remember();
        return note;
    }

    void Remember()
    {
        _title = Title;
        _tags = Tags.ToList();
        _sources = Sources.ToList();
        _created = Created;
        _updated = Updated;
    }

    void ReadHeader(string block, ref string? title, ref DateTime? created, ref DateTime? updated)
    {
        Entry? last = null;
        foreach (var line in block.Length == 0 ? [] : block.TrimEnd('\n').Split('\n'))
        {
            var key = KeyRegex().Match(line);
            if (key.Success) _entries.Add(last = new Entry(key.Groups[1].Value.Trim()) { Lines = { line } });
            // Indented lines, list items and blank lines inside a value belong to the key above.
            else if (last != null && (line.Length == 0 || char.IsWhiteSpace(line[0]) || line.StartsWith("- ", StringComparison.Ordinal) || line == "-"))
                last.Lines.Add(line);
            else { _entries.Add(new Entry("") { Lines = { line } }); last = null; }
        }
        foreach (var e in _entries)
        {
            if (!Known.Contains(e.Key)) continue;
            var value = e.Lines[0][(e.Lines[0].IndexOf(':') + 1)..].Trim();
            switch (e.Key)
            {
                case "title": if (Unquote(value) is { Length: > 0 } t) title = t; break;
                case "created": if (TryDate(value, out var c)) created = c; break;
                case "updated": if (TryDate(value, out var u)) updated = u; break;
                case "tags": Tags = ReadList(e, value).Select(t => t.TrimStart('#')).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); break;
                case "sources": Sources = ReadList(e, value).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); break;
            }
        }
    }

    /// <summary>A list written as [a, b], a, b or one "- a" line each.</summary>
    static IEnumerable<string> ReadList(Entry e, string value)
    {
        var rest = e.Lines.Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0 && l[0] != '#').ToList();
        if (value.Length == 0 || value[0] == '#')
        {
            if (rest.Count == 0 || !rest[0].StartsWith('[')) return rest.Where(l => l.StartsWith('-')).Select(l => Unquote(l[1..].Trim())).Where(s => s.Length > 0).ToList();
            value = "";
        }
        value = string.Join(' ', rest.Prepend(value)).Trim();
        if (value.StartsWith('[') && value.LastIndexOf(']') is > 0 and var close) value = value[1..close];
        return value.Split(',').Select(s => Unquote(s.Trim())).Where(s => s.Length > 0).ToList();
    }

    static string Unquote(string s)
    {
        if (s.Length < 2 || s[0] != s[^1]) return s;
        if (s[0] == '"') return s[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        return s[0] == '\'' ? s[1..^1].Replace("''", "'") : s;
    }

    static bool TryDate(string value, out DateTime d) =>
        DateTime.TryParse(Unquote(value), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d);

    /// <summary>
    /// A new tag, made into one word Obsidian accepts: "#Trip Ideas" becomes "Trip-Ideas" (letters, digits, - _ /).
    /// Capitals are kept; tags are compared without them. Tags already in a note are never passed through here.
    /// </summary>
    public static string CleanTag(string tag)
    {
        var sb = new StringBuilder();
        foreach (var ch in tag.Trim().TrimStart('#'))
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_' or '/') sb.Append(ch);
            else if (char.IsWhiteSpace(ch) && sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        return sb.ToString().Trim('-', '/');
    }

    /// <summary>Whether the text uses Obsidian syntax the built-in editor would damage (links, embeds, callouts).</summary>
    public static bool HasObsidianSyntax(string body) => ObsidianRegex().IsMatch(body);

    static string Quote(string s) => s.Length == 0 || s.IndexOfAny([':', '#', '[', ']', '{', '}', ',', '"', '\'', '&', '*', '!', '|', '>', '%', '@', '`']) >= 0
        || s != s.Trim() ? "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : s;

    static string Flow(IEnumerable<string> items) => "[" + string.Join(", ", items.Select(Quote)) + "]";
    static string Date(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    public string Serialize()
    {
        var lines = _fromFile ? Changes() : NewHeader();
        var sb = new StringBuilder();
        if (_hasHeader || !_fromFile || lines.Count > 0)
        {
            sb.Append("---\n");
            foreach (var l in lines) sb.Append(l).Append('\n');
            sb.Append("---\n");
        }
        var body = Body.Trim('\n').Length == 0 ? "" : Body.TrimStart('\n').TrimEnd('\n');
        if (!_fromFile) sb.Append('\n').Append(body.TrimEnd(' ')).Append('\n');
        else
        {
            // A header added to a file that had none needs a blank line after it.
            sb.Append(!_hasHeader && lines.Count > 0 && _gap.Length == 0 ? "\n" : _gap);
            sb.Append(body);
            if (body.Length > 0) sb.Append(_tail.Length > 0 ? _tail : "\n");
        }
        var text = sb.ToString();
        return _crlf ? text.Replace("\n", "\r\n") : text;
    }

    List<string> NewHeader()
    {
        var lines = new List<string> { "title: " + Quote(Title), "tags: " + Flow(Tags) };
        if (Sources.Count > 0) lines.Add("sources: " + Flow(Sources));
        lines.Add("created: " + Date(Created));
        lines.Add("updated: " + Date(Updated));
        return lines;
    }

    /// <summary>The front matter as it was, with only the changed values rewritten.</summary>
    List<string> Changes()
    {
        var entries = _entries.Select(e => (e.Key, Lines: e.Lines.ToList())).ToList();
        void Set(string key, Func<List<string>, IEnumerable<string>> rewrite, bool addIfMissing)
        {
            int i = entries.FindIndex(e => e.Key == key);
            if (i >= 0) entries[i] = (key, rewrite(entries[i].Lines).ToList());
            else if (addIfMissing) entries.Add((key, rewrite([]).ToList()));
        }

        // The file name already carries the title, so a title line is only added for characters a file name can't have.
        if (Title != _title) Set("title", _ => ["title: " + Quote(Title)], addIfMissing: NotesStore.SafeName(Title) != Title);
        if (!Tags.SequenceEqual(_tags)) Set("tags", old => WriteList("tags", old, _tags, Tags), Tags.Count > 0);
        if (!Sources.SequenceEqual(_sources)) Set("sources", old => WriteList("sources", old, _sources, Sources), Sources.Count > 0);
        if (Created != _created) Set("created", _ => ["created: " + Date(Created)], addIfMissing: false);
        // Without an "updated" line, the file's own modified time says when.
        if (Updated != _updated) Set("updated", _ => ["updated: " + Date(Updated)], addIfMissing: false);
        return entries.SelectMany(e => e.Lines).ToList();
    }

    static IEnumerable<string> WriteList(string key, List<string> old, List<string> before, List<string> after)
    {
        if (old.Count == 0) return [key + ": " + Flow(after)];
        var lines = old.ToList();
        int blanks = 0;
        while (lines.Count > 1 && lines[^1].Length == 0) { lines.RemoveAt(lines.Count - 1); blanks++; }
        var added = after.Count >= before.Count && after.Take(before.Count).SequenceEqual(before) ? after.Skip(before.Count).ToList() : null;
        bool block = lines.Count > 1 && lines.Skip(1).Any(l => l.TrimStart().StartsWith('-'));
        IEnumerable<string> result;
        if (block)
        {
            var indent = lines.Skip(1).First(l => l.TrimStart().StartsWith('-'));
            indent = indent[..indent.IndexOf('-')];
            // Only additions: keep every existing line (and any comments) and add to the end.
            result = added != null ? lines.Concat(added.Select(a => indent + "- " + Quote(a)))
                : after.Count == 0 ? [key + ": []"]
                : after.Select(a => indent + "- " + Quote(a)).Prepend(lines[0]);
        }
        else if (added != null && before.Count > 0 && lines.Count == 1 && lines[0].LastIndexOf(']') is > 0 and var close)
            result = [lines[0][..close] + string.Concat(added.Select(a => ", " + Quote(a))) + lines[0][close..]];
        else result = [key + ": " + Flow(after)];
        return result.Concat(Enumerable.Repeat("", blanks));
    }

    /// <summary>"---" on the first line down to the next "---" or "..."; group 1 is what's between.</summary>
    [GeneratedRegex(@"\A---[ \t]*\n((?:(?!(?:---|\.\.\.)[ \t]*(?:\n|\z))[^\n]*\n)*)(?:---|\.\.\.)[ \t]*(?:\n|\z)")]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^([^\s#\-][^:]*|-[^\s:][^:]*):(?:\s|$)")] private static partial Regex KeyRegex();

    [GeneratedRegex(@"\[\[|^[ \t]*(?:>[ \t]*)+\[!", RegexOptions.Multiline)] private static partial Regex ObsidianRegex();
}
