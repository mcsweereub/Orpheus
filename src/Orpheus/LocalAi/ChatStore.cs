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
    /// <summary>Other sessions in its project that the model is shown before this chat.</summary>
    public List<string> References { get; set; } = new();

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

    public static string? LatestId()
    {
        if (InMemory || !Directory.Exists(Folder)) return null;
        var newest = new DirectoryInfo(Folder).GetFiles("*.json").MaxBy(f => f.LastWriteTimeUtc);
        return newest == null ? null : Path.GetFileNameWithoutExtension(newest.Name);
    }

    public static void Delete(string id)
    {
        try { File.Delete(FileFor(id)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static void Trim()
    {
        foreach (var f in new DirectoryInfo(Folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Skip(Keep)
                     .Where(f => Sessions.WorkProjects.Of("local:" + Path.GetFileNameWithoutExtension(f.Name)) == null)) // work you grouped is kept
            try { f.Delete(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
