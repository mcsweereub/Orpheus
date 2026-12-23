using System.IO;
using System.Text.Json;
using Orpheus.Services;

namespace Orpheus.LocalAi;

/// <summary>
/// Tokens your own chats with local models use, by day: what the model read plus what it wrote, as Night Shift counts its
/// local jobs. Only the daily totals are kept (local-ai\usage.json), so deleting a chat doesn't change them.
/// </summary>
public static class LocalUse
{
    const int KeepDays = 400;
    static readonly Lock Gate = new();
    static SortedDictionary<string, long>? _days;

    /// <summary>More was used. Raised on whichever thread the reply ended on.</summary>
    public static event Action? Changed;

    static string FilePath => Path.Combine(ConfigService.LocalDataDir, "local-ai", "usage.json");
    static string Key(DateTime d) => d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static void Add(long tokens)
    {
        if (tokens <= 0) return;
        lock (Gate)
        {
            var d = Load();
            d[Key(DateTime.Now)] = d.GetValueOrDefault(Key(DateTime.Now)) + tokens;
            while (d.Count > KeepDays) d.Remove(d.Keys.First());
            Save(d);
        }
        Changed?.Invoke();
    }

    /// <summary>Day (yyyy-MM-dd) to tokens; null if there's never been a chat.</summary>
    public static Dictionary<string, long>? Days()
    {
        lock (Gate) return Load() is { Count: > 0 } d ? new(d) : null;
    }

    static SortedDictionary<string, long> Load()
    {
        if (_days != null) return _days;
        try { if (File.Exists(FilePath)) return _days = JsonSerializer.Deserialize<SortedDictionary<string, long>>(File.ReadAllText(FilePath)) ?? new(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return _days = new(); }
        // The first time: chats from before this was counted. They only kept what the model wrote, not what it read.
        _days = new();
        try
        {
            if (Directory.Exists(ChatStore.Folder))
                foreach (var f in Directory.GetFiles(ChatStore.Folder, "*.json"))
                    foreach (var m in ChatStore.Load(Path.GetFileNameWithoutExtension(f))?.Messages ?? [])
                        if (m.Tokens > 0) _days[Key(m.At.ToLocalTime())] = _days.GetValueOrDefault(Key(m.At.ToLocalTime())) + m.Tokens;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Save(_days);
        return _days;
    }

    static void Save(SortedDictionary<string, long> d)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(d));
            File.Move(FilePath + ".tmp", FilePath, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
