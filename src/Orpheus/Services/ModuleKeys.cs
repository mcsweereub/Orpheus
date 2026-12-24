using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace Orpheus.Services;

/// <summary>One key a module reads from the .env file in its project folder.</summary>
public record KeyInfo(string Name, string Label, string About, string GetUrl, bool Optional);

/// <summary>A key and whether the file has a value for it. The value itself is never handed out.</summary>
public record KeyState(KeyInfo Info, bool IsSet);

/// <summary>A project's keys. <paramref name="ModuleId"/> is the module to restart after a change; <paramref name="EnvIgnored"/> false means git could upload the file.</summary>
public record KeyGroup(string Project, string Folder, string ModuleId, IReadOnlyList<KeyState> Keys, bool EnvIgnored);

/// <summary>
/// Sets the keys modules read from their .env files. Values go in and never come back out: nothing here
/// returns, logs or puts one in an error. Files are read the way python-dotenv reads them, and only the
/// line being changed is touched.
/// </summary>
public static class ModuleKeys
{
    const string ClaudeKeys = "https://platform.claude.com/";
    const string AppPasswords = "https://myaccount.google.com/apppasswords";

    static readonly KeyInfo[] Informant =
    [
        new("COMPANIES_HOUSE_API_KEY", "Companies House", "Company records, the basis of every lookup. Free: create an application, then a REST API key.", "https://developer.company-information.service.gov.uk/", false),
        new("TAVILY_API_KEY", "Tavily web search", "Finds mentions, and a missing website or annual report. Free, about 1,000 searches a month.", "https://tavily.com", true),
        new("LAND_REGISTRY_API_KEY", "HM Land Registry", "Property a company owns. Needs a free account and licence.", "https://use-land-property-data.service.gov.uk/", true),
        new("GUARDIAN_API_KEY", "The Guardian", "Adds the Guardian's news archive. Free.", "https://open-platform.theguardian.com/", true),
        new("ANTHROPIC_API_KEY", "Claude API", "Paid per use. Without it your Claude plan is used.", ClaudeKeys, true),
    ];

    static readonly KeyInfo[] Dealer =
    [
        new("TRAVELPAYOUTS_TOKEN", "Travelpayouts", "Needed for real fares; without it the app shows made-up demo ones. Free: join the Aviasales programme and copy the API token.", "https://www.travelpayouts.com/", false),
        new("SERPAPI_KEY", "SerpApi", "Google Flights checks on your trips and the \"Live price\" button. Free plan of 250 searches a month.", "https://serpapi.com/", true),
        new("DUFFEL_TOKEN", "Duffel", "For the \"Live price\" button.", "https://duffel.com/", true),
        new("ALERTS_IMAP_USER", "Alert email address", "The mailbox to read price-alert emails from (read only).", AppPasswords, true),
        new("ALERTS_IMAP_PASSWORD", "Alert email app password", "An app password, not your usual one. For Gmail, turn on 2-step verification first.", AppPasswords, true),
    ];

    static readonly KeyInfo[] Finigan =
    [
        new("ANTHROPIC_API_KEY", "Claude API", "Paid per use, for categorising and advice through the API. Without it your Claude plan is used.", ClaudeKeys, true),
    ];

    /// <summary>Every project with keys: its folder name, the name shown, and the keys.</summary>
    static readonly (string Folder, string Display, KeyInfo[] Keys)[] Projects =
    [
        ("TheInformant", "The Informant", Informant),
        ("Dealer", "Dealer", Dealer),
        ("Finigan", "Finigan", Finigan),
    ];

    /// <summary>The keys a project reads (by folder name), or none.</summary>
    public static IReadOnlyList<KeyInfo> Catalogue(string project) =>
        Projects.FirstOrDefault(p => p.Folder.Equals(project, StringComparison.OrdinalIgnoreCase)).Keys ?? [];

    /// <summary>The projects that are on this PC and have a module in Orpheus.</summary>
    public static List<KeyGroup> Groups()
    {
        var groups = new List<KeyGroup>();
        foreach (var (name, display, keys) in Projects)
        {
            foreach (var m in ConfigService.Current.Modules)
            {
                if (string.IsNullOrWhiteSpace(m.Folder) || PathSafety.IsRemote(m.Folder)) continue;
                var folder = Path.TrimEndingDirectorySeparator(m.Folder);
                var leaf = Path.GetFileName(folder);
                // The Informant's module is its GUI, which reads the keys from the folder beside it.
                if (name == "TheInformant" && leaf.Equals("TheInformantGUI", StringComparison.OrdinalIgnoreCase))
                    folder = Path.Combine(Path.GetDirectoryName(folder) ?? "", name);
                else if (!leaf.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                if (!Directory.Exists(folder)) continue;
                var set = SetNames(folder);
                groups.Add(new KeyGroup(display, folder, m.Id, keys.Select(k => new KeyState(k, set.Contains(k.Name))).ToList(), EnvIgnored(folder)));
                break;
            }
        }
        return groups;
    }

    public static bool IsSet(string folder, string name) => SetNames(folder).Contains(name);

    /// <summary>
    /// Whether git leaves .env out: a simple look through .gitignore. A git folder without one doesn't;
    /// a folder that isn't in git has nothing to upload.
    /// </summary>
    public static bool EnvIgnored(string folder)
    {
        if (PathSafety.IsRemote(folder)) return false;
        try
        {
            var file = Path.Combine(folder, ".gitignore");
            if (!File.Exists(file)) return !Directory.Exists(Path.Combine(folder, ".git"));
            var lines = File.ReadAllLines(file).Select(l => l.Trim()).ToList();
            return !lines.Contains("!.env") && lines.Any(l => l is ".env" or "/.env" or "**/.env" or ".env*" or "*.env");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Saves a key. Returns why not, in plain words, or null.</summary>
    public static string? Set(string folder, string name, string value)
    {
        value = (value ?? "").Trim();
        if (value.Length == 0) return "Type or paste the key first.";
        if (value.Length > 500) return "That's too long: a key can be up to 500 characters.";
        if (value.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029') || HasLoneSurrogate(value))
            return "That has a line break or another hidden character in it. Paste just the key.";
        // python-dotenv swaps ${...} for another setting even inside quotes, so it couldn't be read back.
        if (value.Contains("${")) return "A value containing ${ can't be stored in a .env file.";
        return Write(folder, name, value);
    }

    /// <summary>Empties a key's value. Returns why not, or null.</summary>
    public static string? Remove(string folder, string name) => Write(folder, name, "");

    static bool HasLoneSurrogate(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) i++;
            else if (char.IsSurrogate(s[i])) return true;
        }
        return false;
    }

    // ---- The file ---------------------------------------------------------------------------

    const long MaxBytes = 1024 * 1024;
    static readonly object Writing = new();
    static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>Why this file mustn't be touched, or null. A link could point anywhere, including another computer.</summary>
    static string? Refuse(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget != null || (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            return $"{info.Name} is a link to another file, so Orpheus leaves it alone.";
        return info.Exists && info.Length > MaxBytes ? $"{info.Name} is far too big to be a settings file." : null;
    }

    /// <summary>
    /// The file as text with one character per byte, so that everything not being changed is written back
    /// exactly as it was, whatever its encoding. The BOM is left off.
    /// </summary>
    static (string Text, bool Bom) Load(string path)
    {
        var bytes = File.ReadAllBytes(path);
        bool bom = bytes.AsSpan().StartsWith(Bom);
        return (Encoding.Latin1.GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0)), bom);
    }

    static HashSet<string> SetNames(string folder)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (PathSafety.IsRemote(folder)) return set;
        try
        {
            var path = Path.Combine(folder, ".env");
            if (Refuse(path) != null || !File.Exists(path)) return set;
            // The last line for a name is the one that counts.
            foreach (var b in Parse(Load(path).Text))
                if (b.Key != null)
                {
                    if (string.IsNullOrEmpty(b.Value)) set.Remove(b.Key);
                    else set.Add(b.Key);
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        return set;
    }

    static string? Write(string folder, string name, string value)
    {
        if (!Projects.Any(p => p.Keys.Any(k => k.Name == name))) return "Orpheus doesn't know that key.";
        if (string.IsNullOrWhiteSpace(folder) || PathSafety.IsRemote(folder)) return "Orpheus only changes files on this PC, not on a network.";
        lock (Writing)
        {
            string? temp = null;
            try
            {
                if (!Directory.Exists(folder)) return "That project's folder isn't there any more.";
                var path = Path.Combine(folder, ".env");
                var example = Path.Combine(folder, ".env.example");
                if (Refuse(path) is { } no) return no;
                bool exists = File.Exists(path);
                if (!exists && value.Length == 0) return null;
                var from = exists ? path : example;
                if (!exists && Refuse(example) is { } noExample) return noExample;
                var (text, bom) = File.Exists(from) ? Load(from) : ("", false);

                var updated = Change(text, name, value);
                if (updated == null) return "The .env file has a line that isn't written properly (an unclosed quote?), so this couldn't be saved. Fix it by hand first.";

                temp = Path.Combine(folder, $".env.{Guid.NewGuid():N}.tmp");
                using (var f = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (bom) f.Write(Bom);
                    f.Write(Encoding.Latin1.GetBytes(updated));
                    f.Flush(true);
                }
                if (exists) File.Replace(temp, path, null, ignoreMetadataErrors: true);
                else File.Move(temp, path);
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return "Couldn't save the .env file. Check that it isn't open in another program or marked read-only.";
            }
            finally
            {
                // It holds the key, so it never stays behind.
                if (temp != null)
                    try { File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    /// <summary>The file with this key's value changed, or null if it wouldn't then read back as that value.</summary>
    static string? Change(string text, string name, string value)
    {
        // Bytes, one per character, like the rest of the text.
        var written = Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(Quoted(value)));
        var lines = Parse(text);
        var live = lines.Where(b => b.Key == name).ToList();
        if (live.Count > 0)
        {
            // Saving changes the line that counts; removing empties every one, so no old copy of the key is left.
            foreach (var b in (value.Length == 0 ? live : [live[^1]]).AsEnumerable().Reverse())
            {
                var rest = text[b.ValueEnd..];
                var piece = (b.HasEquals ? "" : "=") + written + (rest.StartsWith('#') ? " " : "");
                text = text[..b.ValueStart] + piece + rest;
            }
        }
        else if (value.Length > 0)
        {
            var commented = new Regex($@"\G#+[ \t]*(?:export[ \t]+)?{Regex.Escape(name)}[ \t]*=[^\r\n]*");
            var old = lines.Where(b => b.Key == null).Select(b => commented.Match(text, b.Start)).FirstOrDefault(m => m.Success);
            if (old != null) text = text[..old.Index] + $"{name}={written}" + text[(old.Index + old.Length)..];
            else
            {
                var newline = text.Contains("\r\n") ? "\r\n" : "\n";
                if (text.Length > 0 && !text.EndsWith('\n') && !text.EndsWith('\r')) text += newline;
                text += $"{name}={written}{newline}";
            }
        }
        else return text;

        var now = Parse(text).LastOrDefault(b => b.Key == name)?.Value ?? "";
        return now == Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(value)) ? text : null;
    }

    /// <summary>Plain when that's safe; otherwise single quotes, where only \ and ' need escaping.</summary>
    static string Quoted(string value) =>
        value.Any(c => c is '#' or '\'' or '"' or '\\' || char.IsWhiteSpace(c))
            ? "'" + value.Replace(@"\", @"\\").Replace("'", @"\'") + "'"
            : value;

    /// <summary>One statement: where it starts, the part a new value replaces, and what it says.</summary>
    sealed record Binding(string? Key, string? Value, int Start, int ValueStart, int ValueEnd, bool HasEquals);

    // python-dotenv's parser (dotenv/parser.py), step for step, so a file means the same here as to the module.
    const string Space = @"[ \t\v\f]";
    static Regex At(string pattern) => new(@"\G(?:" + pattern + ")", RegexOptions.Compiled);
    static readonly Regex
        Blank = At(@"[ \t\v\f\r\n]*"),
        Export = At($"(?:export{Space}+)?"),
        QuotedKey = At("'([^']+)'"),
        PlainKey = At(@"([^=# \t\v\f\r\n]+)"),
        Spaces = At($"{Space}*"),
        Equals_ = At($"={Space}*"),
        SingleValue = At(@"'((?:\\[\s\S]|[^'\\])*)'"),
        DoubleValue = At("\"((?:\\\\[\\s\\S]|[^\"\\\\])*)\""),
        PlainValue = At(@"[^\r\n]*"),
        Comment = At($@"(?:{Space}*#[^\r\n]*)?"),
        EndOfLine = At($@"{Space}*(?:\r\n|\n|\r|\z)"),
        RestOfLine = At(@"[^\r\n]*(?:\r\n|\r|\n)?"),
        InlineComment = new($@"{Space}+#.*"),
        SingleEscapes = new(@"\\([\\'])"),
        DoubleEscapes = new(@"\\([\\'""abfnrtv])");

    static List<Binding> Parse(string text)
    {
        var list = new List<Binding>();
        int pos = 0;
        Match? Read(Regex r)
        {
            var m = r.Match(text, pos);
            if (!m.Success) return null;
            pos += m.Length;
            return m;
        }

        while (pos < text.Length)
        {
            Read(Blank);
            if (pos >= text.Length) break;
            int start = pos;
            Binding? Statement()
            {
                Read(Export);
                string? key = null;
                if (pos >= text.Length) return null;
                if (text[pos] != '#')
                {
                    var k = Read(text[pos] == '\'' ? QuotedKey : PlainKey);
                    if (k == null) return null;
                    key = k.Groups[1].Value;
                }
                Read(Spaces);
                string? value = null;
                int from = pos, to = pos;
                bool equals = pos < text.Length && text[pos] == '=';
                if (equals)
                {
                    from = pos + 1;
                    var eq = Read(Equals_)!;
                    char c = pos < text.Length ? text[pos] : '\n';
                    if (eq.Length > 1 && c == '#') { value = ""; to = from; }
                    else if (c is '\'' or '"')
                    {
                        var v = Read(c == '\'' ? SingleValue : DoubleValue);
                        if (v == null) return null;
                        value = Unescape(v.Groups[1].Value, c == '\'' ? SingleEscapes : DoubleEscapes);
                        to = pos;
                    }
                    else if (c is '\r' or '\n') { value = ""; to = pos; }
                    else
                    {
                        int begin = pos;
                        var raw = Read(PlainValue)!.Value;
                        var note = InlineComment.Match(raw);
                        if (note.Success) raw = raw[..note.Index];
                        value = raw.TrimEnd(' ', '\t', '\v', '\f');
                        to = note.Success ? begin + note.Index : pos;
                    }
                }
                Read(Comment);
                return Read(EndOfLine) == null ? null : new Binding(key, value, start, from, to, equals);
            }

            if (Statement() is { } b) list.Add(b);
            else Read(RestOfLine);
        }
        return list;
    }

    static string Unescape(string s, Regex escapes) => escapes.Replace(s, m => m.Groups[1].Value switch
    {
        "a" => "\a", "b" => "\b", "f" => "\f", "n" => "\n", "r" => "\r", "t" => "\t", "v" => "\v",
        var c => c,
    });
}
