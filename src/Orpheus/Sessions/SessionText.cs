using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orpheus.LocalAi;

namespace Orpheus.Sessions;

/// <summary>What was said in a saved conversation, without tool calls, thinking or the notes programs add to messages.</summary>
public static partial class SessionText
{
    public sealed record Line(string Role, string Text);

    [GeneratedRegex(@"<(system-reminder|ide_[a-z_]+|local-command-[a-z]+|command-[a-z]+)\b[^>]*>.*?</\1>", RegexOptions.Singleline)]
    private static partial Regex Added();

    /// <summary>A user or assistant message in a Claude Code session file; null for anything else.</summary>
    internal static Line? Message(JsonElement o)
    {
        var type = SessionIndex.Str(o, "type");
        if (type is not ("user" or "assistant") || True(o, "isSidechain") || True(o, "isMeta") || True(o, "isCompactSummary")) return null;
        if (!o.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("content", out var c)) return null;
        var text = c.ValueKind switch
        {
            JsonValueKind.String => c.GetString() ?? "",
            JsonValueKind.Array => string.Join("\n", c.EnumerateArray().Where(b => SessionIndex.Str(b, "type") == "text").Select(b => SessionIndex.Str(b, "text"))),
            _ => "",
        };
        text = Added().Replace(text, "").Trim();
        return text.Length == 0 ? null : new(type, text);
    }

    static bool True(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>The whole conversation, or null if it's no longer on this PC. Reads files: call it off the UI thread.</summary>
    public static List<Line>? Read(string key)
    {
        if (!SessionIndex.IsClaude(key))
            return ChatStore.Load(SessionIndex.IdOf(key))?.Messages.Where(m => m.Content.Trim().Length > 0).Select(m => new Line(m.Role, m.Content.Trim())).ToList();
        if (SessionIndex.ClaudeFile(SessionIndex.IdOf(key)) is not { } path) return null;
        var lines = new List<Line>();
        try
        {
            using var r = new StreamReader(SessionIndex.Open(path), Encoding.UTF8);
            while (r.ReadLine() is { } line)
            {
                // Most of a long session is tool output; skip it without parsing.
                if (!line.Contains("\"type\":\"user\"") && !line.Contains("\"type\":\"assistant\"")) continue;
                using var doc = SessionIndex.TryParse(line);
                if (doc == null || Message(doc.RootElement) is not { } m) continue;
                if (lines.Count > 0 && lines[^1].Role == m.Role) lines[^1] = new(m.Role, lines[^1].Text + "\n\n" + m.Text);
                else lines.Add(m);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return lines.Count > 0 ? lines : null; }
        return lines;
    }

    static string Show(Line l) => (l.Role == "user" ? "User: " : "Assistant: ") + l.Text;

    /// <summary>The conversation cut into parts of about <paramref name="size"/> characters, at message ends where possible.</summary>
    public static List<string> Parts(IEnumerable<Line> lines, int size)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        foreach (var l in lines)
        {
            var t = Show(l) + "\n\n";
            if (sb.Length > 0 && sb.Length + t.Length > size) { parts.Add(sb.ToString().TrimEnd()); sb.Clear(); }
            while (t.Length > size) { parts.Add(t[..size]); t = t[size..]; }
            sb.Append(t);
        }
        if (sb.Length > 0) parts.Add(sb.ToString().TrimEnd());
        return parts;
    }

    /// <summary>Passages where the words come closest together, best first: every word if any passage has them all, else most of them.</summary>
    public static List<string> Search(IReadOnlyList<Line> lines, string query, int max, int around = 500)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim('"', ',', '.', '?')).Where(w => w.Length > 1).Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
        if (words.Count == 0) return new();
        var hits = lines.Select((l, i) => (l, i, n: words.Count(w => l.Text.Contains(w, StringComparison.OrdinalIgnoreCase)))).Where(x => x.n > 0).ToList();
        if (hits.Count == 0) return new();
        int best = hits.Max(h => h.n);
        return hits.Where(h => h.n * 2 >= best).OrderByDescending(h => h.n).ThenByDescending(h => h.i).Take(max).Select(h =>
        {
            int at = words.Select(w => h.l.Text.IndexOf(w, StringComparison.OrdinalIgnoreCase)).Where(x => x >= 0).Min();
            int from = Math.Max(0, at - around), to = Math.Min(h.l.Text.Length, at + around);
            return (h.l.Role == "user" ? "User: " : "Assistant: ") + (from > 0 ? "…" : "") + h.l.Text[from..to] + (to < h.l.Text.Length ? "…" : "");
        }).ToList();
    }

    /// <summary>A conversation squeezed into <paramref name="max"/> characters for a small model: how it began, then its latest part.</summary>
    public static string Digest(IReadOnlyList<Line> lines, int max)
    {
        var all = string.Join("\n\n", lines.Select(Show));
        if (all.Length <= max) return all;
        int head = max / 4;
        return all[..head].TrimEnd() + "\n\n[…middle left out…]\n\n" + all[^(max - head)..].TrimStart();
    }
}
