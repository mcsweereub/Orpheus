using System.IO;
using System.Text.Json;
using Orpheus.Services;

namespace Orpheus.LocalAi;

public sealed class ChatMessage
{
    /// <summary>"user" or "assistant".</summary>
    public string Role { get; set; } = "user";
    public string Content { get; set; } = "";
    /// <summary>What the model thought before answering (when thinking is on).</summary>
    public string Thinking { get; set; } = "";
    public string Model { get; set; } = "";
    public double TokensPerSecond { get; set; }
    public long Tokens { get; set; }
    public double Seconds { get; set; }
    /// <summary>Stopped by you, or cut off by an error (shown under the reply).</summary>
    public string Note { get; set; } = "";
    public DateTime At { get; set; } = DateTime.Now;
}

public sealed class Conversation
{
    public string Id { get; set; } = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff");
    public string Title { get; set; } = "";
    public DateTime Updated { get; set; } = DateTime.Now;
    public List<ChatMessage> Messages { get; set; } = new();

    public string DisplayTitle => Title.Length > 0 ? Title
        : Messages.FirstOrDefault(m => m.Role == "user")?.Content is { Length: > 0 } first ? Shorten(first, 60) : "New chat";

    public static string Shorten(string s, int max)
    {
        s = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    }
}

/// <summary>
/// Local AI chats, one JSON file each in the local data folder (local-ai\chats), newest kept. They stay on this
/// PC: the folder isn't synced or sent anywhere.
/// </summary>
public static class ChatStore
{
    const int Keep = 200;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Folder => Path.Combine(ConfigService.LocalDataDir, "local-ai", "chats");

    /// <summary>Capture tool: keep chats in memory only.</summary>
    public static bool InMemory { get; set; }

    static string FileFor(string id) => Path.Combine(Folder, string.Concat(id.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-')) + ".json");

    public static void Save(Conversation c)
    {
        if (InMemory || c.Messages.Count == 0) return;
        try
        {
            Directory.CreateDirectory(Folder);
            var file = FileFor(c.Id);
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(c, Json));
            File.Move(tmp, file, true);
            Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static Conversation? Load(string id)
    {
        try { return JsonSerializer.Deserialize<Conversation>(File.ReadAllText(FileFor(id))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <summary>Saved chats, newest first (id, title, when).</summary>
    public static List<(string Id, string Title, DateTime Updated)> List(int max = 30)
    {
        if (InMemory || !Directory.Exists(Folder)) return new();
        var result = new List<(string, string, DateTime)>();
        foreach (var f in new DirectoryInfo(Folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(max))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f.FullName));
                var c = doc.Deserialize<Conversation>();
                if (c != null) result.Add((c.Id, c.DisplayTitle, c.Updated));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return result;
    }

    public static string? LatestId() => List(1).Select(x => x.Id).FirstOrDefault();

    public static void Delete(string id)
    {
        try { File.Delete(FileFor(id)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void Trim()
    {
        foreach (var f in new DirectoryInfo(Folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(Keep))
            try { f.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
