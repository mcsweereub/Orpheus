using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Orpheus.Claude;
using Orpheus.LocalAi;

namespace Orpheus.Sessions;

/// <summary>One saved conversation. Key is "claude:&lt;session id&gt;" or "local:&lt;chat id&gt;".</summary>
public sealed record SessionInfo(string Key, string Title, DateTime Updated, string Folder, string Source, bool Background)
{
    public bool IsClaude => SessionIndex.IsClaude(Key);
    public string Id => SessionIndex.IdOf(Key);
}

/// <summary>
/// Every conversation on this PC: Claude Code's own session files (~/.claude/projects, whichever program made them) and the
/// Local AI chats. Only the start and end of a Claude session is read to list it, and what was read is remembered until
/// the file changes, so a long list stays quick.
/// </summary>
public static class SessionIndex
{
    public static bool IsClaude(string key) => key.StartsWith("claude:", StringComparison.Ordinal);
    public static string IdOf(string key) => key[(key.IndexOf(':') + 1)..];
    public static string ClaudeKey(string id) => "claude:" + id.ToLowerInvariant();

    /// <summary>Test tool: another ~/.claude/projects.</summary>
    internal static string? TestRoot { get; set; }

    internal static string Root
    {
        get
        {
            if (TestRoot != null) return TestRoot;
            var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrWhiteSpace(dir)) dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return Path.Combine(dir, "projects");
        }
    }

    sealed record Cached(long Size, DateTime Written, SessionInfo? Info);
    static readonly ConcurrentDictionary<string, Cached> Seen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>All conversations, newest first. Reads files: call it off the UI thread.</summary>
    public static List<SessionInfo> List(bool claude, bool local)
    {
        var all = new List<SessionInfo>();
        if (claude) foreach (var f in ClaudeFiles()) if (Read(f, ReadClaude) is { } s) all.Add(s);
        if (local && !ChatStore.InMemory)
            foreach (var f in Files(ChatStore.Folder, "*.json")) if (Read(f, ReadLocal) is { } s) all.Add(s);
        return all.OrderByDescending(s => s.Updated).ToList();
    }

    static IEnumerable<FileInfo> ClaudeFiles()
    {
        List<string> folders;
        try { folders = Directory.Exists(Root) ? Directory.GetDirectories(Root).ToList() : new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { yield break; }
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in folders.Append(SessionArchive.Folder)) // the kept ones last: only those Claude Code has cleared
            foreach (var f in Files(d, "*.jsonl"))
                if (Guid.TryParse(Path.GetFileNameWithoutExtension(f.Name), out _) && seen.Add(f.Name)) yield return f;
    }

    static FileInfo[] Files(string folder, string pattern)
    {
        try { return Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles(pattern) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    static SessionInfo? Read(FileInfo f, Func<FileInfo, SessionInfo?> read)
    {
        try
        {
            if (Seen.TryGetValue(f.FullName, out var c) && c.Size == f.Length && c.Written == f.LastWriteTimeUtc) return c.Info;
            var info = read(f);
            Seen[f.FullName] = new(f.Length, f.LastWriteTimeUtc, info);
            return info;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>The session file for an id: Claude Code's own, or the one kept for a project. Null if there's neither.</summary>
    public static string? ClaudeFile(string id) => LiveFile(id) ?? SessionArchive.File(id);

    /// <summary>Claude Code's name for the folder a working folder's sessions are saved in.</summary>
    internal static string FolderName(string folder) => new(folder.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());

    internal static string? LiveFile(string id)
    {
        if (!Guid.TryParse(id, out var g)) return null;
        try { return Directory.Exists(Root) ? Directory.GetDirectories(Root).Select(d => Path.Combine(d, g + ".jsonl")).FirstOrDefault(File.Exists) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static SessionInfo? Find(string key)
    {
        if (IsClaude(key)) return ClaudeFile(IdOf(key)) is { } p ? Read(new FileInfo(p), ReadClaude) : null;
        return ChatStore.Load(IdOf(key)) is { } c ? Info(c) : null;
    }

    /// <summary>The newest conversation held in this folder by hand (not a background run or a dashboard question).</summary>
    public static string? LatestIn(string folder) =>
        List(true, false).FirstOrDefault(s => !s.Background && s.Source != Dashboard && SameFolder(s.Folder, folder))?.Id;

    public static bool SameFolder(string a, string b) => string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    // ---------- Claude Code session files ----------

    public const string Dashboard = "Dashboard";
    const int HeadBytes = 512 * 1024, TailBytes = 256 * 1024;

    static SessionInfo? ReadClaude(FileInfo f)
    {
        string? folder = null, entry = null, prompt = null, title = null, named = null;
        using var s = Open(f.FullName);
        foreach (var line in Lines(Block(s, 0, HeadBytes), cutStart: false, cutEnd: s.Length > HeadBytes))
        {
            if (folder != null && prompt != null) break;
            if (!line.StartsWith('{') || !line.Contains("\"cwd\"")) continue;
            using var doc = TryParse(line);
            if (doc == null) continue;
            var o = doc.RootElement;
            folder ??= Str(o, "cwd");
            entry ??= Str(o, "entrypoint");
            if (prompt == null && SessionText.Message(o) is { Role: "user" } m) prompt = m.Text;
        }
        // Titles are written again as the conversation goes on: the last one counts, and one you gave beats Claude's own.
        var tail = Block(s, Math.Max(0, s.Length - TailBytes), TailBytes);
        foreach (var line in Lines(tail, cutStart: s.Length > TailBytes, cutEnd: false).Reverse())
        {
            if (!line.Contains("-title\"")) continue;
            using var doc = TryParse(line);
            if (doc == null) continue;
            if (Str(doc.RootElement, "type") == "custom-title") { named = Str(doc.RootElement, "customTitle"); break; }
            if (Str(doc.RootElement, "type") == "ai-title") title ??= Str(doc.RootElement, "aiTitle");
        }
        if (folder == null || (prompt == null && title == null && named == null)) return null; // opened but never used
        bool headless = entry?.StartsWith("sdk", StringComparison.Ordinal) == true;
        bool shift = Regex.IsMatch(folder, @"[\\/][._]nightshift", RegexOptions.IgnoreCase);
        bool dash = headless && !shift && SameFolder(folder, ClaudeCode.WorkingFolder);
        var source = shift ? "Night Shift" : dash ? Dashboard : headless ? "Background" : entry switch
        {
            "claude-vscode" => "VS Code", "claude-desktop" => "Desktop app", _ => "Claude Code",
        };
        var name = new[] { named, title, prompt }.First(x => !string.IsNullOrWhiteSpace(x))!;
        return new(ClaudeKey(Path.GetFileNameWithoutExtension(f.Name)), Conversation.Shorten(name, 80), f.LastWriteTime, folder, source, shift || (headless && !dash));
    }

    internal static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);

    static string Block(FileStream s, long from, int max)
    {
        s.Position = from;
        var buf = new byte[(int)Math.Min(max, s.Length - from)];
        int n = s.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false);
        return Encoding.UTF8.GetString(buf, 0, n);
    }

    static IEnumerable<string> Lines(string block, bool cutStart, bool cutEnd)
    {
        var lines = block.Split('\n').AsEnumerable();
        if (cutStart) lines = lines.Skip(1);
        if (cutEnd) lines = lines.SkipLast(1);
        return lines;
    }

    internal static JsonDocument? TryParse(string line) { try { return JsonDocument.Parse(line); } catch (JsonException) { return null; } }

    internal static string? Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    // ---------- Local AI chats ----------

    static SessionInfo? ReadLocal(FileInfo f) =>
        JsonSerializer.Deserialize<Conversation>(File.ReadAllText(f.FullName)) is { Messages.Count: > 0 } c ? Info(c) : null;

    static SessionInfo Info(Conversation c) =>
        new("local:" + c.Id, c.DisplayTitle, c.Updated, "", c.Messages.LastOrDefault(m => m.Model.Length > 0)?.Model ?? "Local AI", false);
}
