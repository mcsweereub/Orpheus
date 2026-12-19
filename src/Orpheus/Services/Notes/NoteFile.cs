using System.Globalization;
using System.Text;

namespace Orpheus.Services.Notes;

/// <summary>
/// One note: a Markdown file with a small YAML front matter block (title, tags, sources, created, updated).
/// Only that simple subset of YAML is written; keys Orpheus doesn't know (added in Obsidian, say) are kept as they are.
/// </summary>
public sealed class NoteFile
{
    public string Title { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    /// <summary>Modules (or "you", "claude") that wrote to this note.</summary>
    public List<string> Sources { get; set; } = new();
    public DateTime Created { get; set; } = DateTime.UtcNow;
    public DateTime Updated { get; set; } = DateTime.UtcNow;
    public string Body { get; set; } = "";
    /// <summary>Front matter lines Orpheus doesn't manage, written back unchanged.</summary>
    public List<string> OtherFrontMatter { get; } = new();

    static readonly string[] Known = ["title", "tags", "sources", "created", "updated"];

    public static NoteFile Parse(string text, string fallbackTitle)
    {
        var note = new NoteFile { Title = fallbackTitle };
        text = text.Replace("\r\n", "\n");
        if (text.Length > 0 && text[0] == (char)0xFEFF) text = text[1..];
        if (text.StartsWith("---\n", StringComparison.Ordinal))
        {
            int end = text.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end > 0 && (end + 4 == text.Length || text[end + 4] == '\n'))
            {
                ParseFrontMatter(note, text[4..end].Split('\n'));
                text = end + 5 <= text.Length ? text[(end + 5)..] : "";
            }
        }
        note.Body = text.TrimStart('\n');
        return note;
    }

    static void ParseFrontMatter(NoteFile note, string[] lines)
    {
        string? listKey = null;
        var pendingOther = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (listKey != null && line.TrimStart().StartsWith("- ", StringComparison.Ordinal))
            {
                var item = Unquote(line.TrimStart()[2..].Trim());
                if (listKey == "tags") note.Tags.Add(CleanTag(item));
                else if (listKey == "sources") note.Sources.Add(item);
                else note.OtherFrontMatter.Add(raw);
                continue;
            }
            listKey = null;
            int colon = line.IndexOf(':');
            if (colon <= 0 || char.IsWhiteSpace(line[0])) { note.OtherFrontMatter.Add(raw); continue; }
            var key = line[..colon].Trim();
            var value = line[(colon + 1)..].Trim();
            if (!Known.Contains(key)) { note.OtherFrontMatter.Add(raw); if (value.Length == 0) listKey = key; continue; }
            switch (key)
            {
                case "title": if (value.Length > 0) note.Title = Unquote(value); break;
                case "created": if (TryDate(value, out var c)) note.Created = c; break;
                case "updated": if (TryDate(value, out var u)) note.Updated = u; break;
                case "tags":
                case "sources":
                    var list = key == "tags" ? note.Tags : note.Sources;
                    if (value.Length == 0) { listKey = key; break; }
                    foreach (var item in SplitInline(value)) list.Add(key == "tags" ? CleanTag(item) : item);
                    break;
            }
        }
        note.Tags = note.Tags.Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        note.Sources = note.Sources.Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    static IEnumerable<string> SplitInline(string value)
    {
        if (value.StartsWith('[') && value.EndsWith(']')) value = value[1..^1];
        return value.Split(',').Select(s => Unquote(s.Trim())).Where(s => s.Length > 0);
    }

    static string Unquote(string s) =>
        s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\''))
            ? s[1..^1].Replace("\\\"", "\"").Replace("''", "'")
            : s;

    static bool TryDate(string value, out DateTime d) =>
        DateTime.TryParse(Unquote(value), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d);

    /// <summary>Tags are single words: "#Trip Ideas" becomes "trip-ideas" (Obsidian's rules: letters, digits, - _ /).</summary>
    public static string CleanTag(string tag)
    {
        var sb = new StringBuilder();
        foreach (var ch in tag.Trim().TrimStart('#').ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch) || ch is '-' or '_' or '/') sb.Append(ch);
            else if (char.IsWhiteSpace(ch) && sb.Length > 0 && sb[^1] != '-') sb.Append('-');
        }
        return sb.ToString().Trim('-', '/');
    }

    static string Quote(string s) => s.Length == 0 || s.IndexOfAny([':', '#', '[', ']', '{', '}', ',', '"', '\'', '&', '*', '!', '|', '>', '%', '@', '`']) >= 0
        || s != s.Trim() ? "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"" : s;

    static string List(IEnumerable<string> items) => "[" + string.Join(", ", items.Select(Quote)) + "]";

    public string Serialize()
    {
        var sb = new StringBuilder();
        sb.Append("---\n");
        sb.Append("title: ").Append(Quote(Title)).Append('\n');
        sb.Append("tags: ").Append(List(Tags)).Append('\n');
        if (Sources.Count > 0) sb.Append("sources: ").Append(List(Sources)).Append('\n');
        sb.Append("created: ").Append(Created.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("updated: ").Append(Updated.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)).Append('\n');
        foreach (var l in OtherFrontMatter) sb.Append(l).Append('\n');
        sb.Append("---\n\n");
        sb.Append(Body.TrimEnd('\n', ' ')).Append('\n');
        return sb.ToString();
    }
}
