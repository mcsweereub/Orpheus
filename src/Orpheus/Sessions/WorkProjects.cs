using System.IO;
using System.Text.Json;
using Orpheus.Services;

namespace Orpheus.Sessions;

/// <summary>A conversation in a project. The title and folder are kept so it can still be named if its file is gone.</summary>
public sealed class ProjectSession
{
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>When it was last used; null until its first message is saved.</summary>
    public DateTime? Updated { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;
}

/// <summary>A piece of work: conversations, from Claude and Local AI, that can look things up in each other.</summary>
public sealed class WorkProject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string Name { get; set; } = "";
    /// <summary>What the work is about; given to every conversation in the project.</summary>
    public string About { get; set; } = "";
    /// <summary>Whether Claude may read the Local AI chats in it. Off until you say so: reading one sends it to Anthropic.</summary>
    public bool ShareLocal { get; set; }
    public bool Collapsed { get; set; }
    public List<ProjectSession> Sessions { get; set; } = new();
}

/// <summary>Your projects and the names you gave conversations (projects.json in the settings folder). UI thread only.</summary>
public static class WorkProjects
{
    sealed class Store
    {
        public List<WorkProject> Projects { get; set; } = new();
        public Dictionary<string, string> Names { get; set; } = new();
    }

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    static string FilePath => Path.Combine(ConfigService.DataDir, "projects.json");
    static Store? _store;
    static Store Data => _store ??= Load();

    /// <summary>Capture tool: keep changes in memory only.</summary>
    public static bool InMemory { get; set; }

    public static event Action? Changed;
    public static IReadOnlyList<WorkProject> All => Data.Projects;

    static Store Load()
    {
        if (InMemory || !File.Exists(FilePath)) return new();
        try
        {
            var s = JsonSerializer.Deserialize<Store>(File.ReadAllText(FilePath)) ?? new();
            s.Projects ??= new();
            s.Names ??= new();
            foreach (var p in s.Projects) p.Sessions = (p.Sessions ?? new()).Where(x => x?.Key?.Contains(':') == true).ToList();
            return s;
        }
        catch (JsonException)
        {
            try { File.Copy(FilePath, Path.ChangeExtension(FilePath, ".broken.json"), true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return new();
        }
    }

    public static void Save()
    {
        if (!InMemory)
            try
            {
                Directory.CreateDirectory(ConfigService.DataDir);
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(Data, Json));
                File.Move(tmp, FilePath, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Changed?.Invoke();
    }

    /// <summary>Holds on to the projects' Claude sessions (see <see cref="SessionArchive"/>), in the background.</summary>
    public static Task KeepSessions()
    {
        if (InMemory) return Task.CompletedTask;
        var keys = Data.Projects.SelectMany(p => p.Sessions).Select(s => s.Key).ToList();
        return Task.Run(() => SessionArchive.Update(keys));
    }

    public static WorkProject? Of(string key) => Data.Projects.FirstOrDefault(p => p.Sessions.Any(s => s.Key == key));
    public static bool SameProject(string a, string b) => a != b && Of(a) is { } p && p == Of(b);

    public static string NameOf(string key, string title) => Data.Names.GetValueOrDefault(key) is { Length: > 0 } n ? n : title.Length > 0 ? title : "New chat";

    /// <summary>An empty name goes back to the conversation's own title.</summary>
    public static void Rename(string key, string name)
    {
        if (name.Trim().Length == 0) Data.Names.Remove(key); else Data.Names[key] = name.Trim();
        Save();
    }

    public static void Add(WorkProject p) { Data.Projects.Insert(0, p); Save(); }
    public static void Remove(WorkProject p) { Data.Projects.Remove(p); Save(); }

    /// <summary>Puts a conversation in a project (null = none). It's in one project at a time.</summary>
    public static void Move(string key, WorkProject? to, SessionInfo? info = null)
    {
        var entry = Of(key)?.Sessions.First(s => s.Key == key) ?? new ProjectSession { Key = key };
        foreach (var p in Data.Projects) p.Sessions.RemoveAll(s => s.Key == key);
        if (info != null) Fill(entry, info);
        to?.Sessions.Insert(0, entry);
        Save();
        _ = KeepSessions();
    }

    /// <summary>After a conversation is deleted.</summary>
    public static void Forget(string key)
    {
        Data.Names.Remove(key);
        Move(key, null);
    }

    static bool Fill(ProjectSession s, SessionInfo i)
    {
        if (s.Title == i.Title && s.Folder == i.Folder && s.Updated == i.Updated) return false;
        (s.Title, s.Folder, s.Updated) = (i.Title, i.Folder, i.Updated);
        return true;
    }

    /// <summary>Brings the kept titles and dates up to date, and drops chats that were started in a project but never used (an hour on, in case the first message is still on its way).</summary>
    public static void Update(IReadOnlyDictionary<string, SessionInfo> found, IReadOnlySet<string> open)
    {
        bool changed = false;
        foreach (var p in Data.Projects)
        {
            foreach (var s in p.Sessions) if (found.TryGetValue(s.Key, out var i)) changed |= Fill(s, i);
            changed |= p.Sessions.RemoveAll(s => s.Updated == null && DateTime.Now - s.Added > TimeSpan.FromHours(1) && !open.Contains(s.Key) && !found.ContainsKey(s.Key)) > 0;
        }
        if (changed) Save();
    }
}
