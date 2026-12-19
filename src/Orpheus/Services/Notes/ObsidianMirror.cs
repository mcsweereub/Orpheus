using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Orpheus.Services.Notes;

/// <summary>
/// Keeps a copy of your notes inside an Obsidian vault (Settings → Notes), in its own subfolder.
/// The copy goes one way, Orpheus → vault. A vault file you edited in Obsidian is never overwritten: Orpheus remembers
/// what it last wrote there and, if the file differs, leaves it alone and says so in Settings.
/// </summary>
public static class ObsidianMirror
{
    static readonly object Gate = new();
    static Dictionary<string, string>? _written;
    static string StatePath => Path.Combine(ConfigService.LocalDataDir, "notes-mirror.json");

    public static bool Enabled => VaultFolder() != null;

    /// <summary>The subfolder inside the vault that Orpheus writes to, or null when off or the vault is missing.</summary>
    public static string? VaultFolder()
    {
        var s = ConfigService.Current.Notes;
        if (string.IsNullOrWhiteSpace(s.ObsidianVault) || !Directory.Exists(s.ObsidianVault)) return null;
        var sub = NotesStore.CleanFolder(s.ObsidianSubfolder);
        return sub.Length == 0 ? s.ObsidianVault : Path.Combine(s.ObsidianVault, sub.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>Whether a folder looks like an Obsidian vault (it has the .obsidian settings folder).</summary>
    public static bool LooksLikeVault(string folder) => Directory.Exists(Path.Combine(folder, ".obsidian"));

    static Dictionary<string, string> Written()
    {
        if (_written != null) return _written;
        try { _written = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(StatePath)) ?? new(); }
        catch { _written = new(); }
        _written = new Dictionary<string, string>(_written, StringComparer.OrdinalIgnoreCase);
        return _written;
    }

    static void SaveState()
    {
        try { File.WriteAllText(StatePath, JsonSerializer.Serialize(_written)); } catch (IOException) { }
    }

    static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n"))));

    /// <summary>Copies one note into the vault (called after every write to the notes folder).</summary>
    public static void Copy(string rel, string content)
    {
        if (VaultFolder() is not { } dest) return;
        lock (Gate)
        {
            try
            {
                if (CopyOne(dest, rel, content) is { } problem) Report(problem);
                else Report(null);
                SaveState();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Report($"Couldn't copy {rel} to the vault: {ex.Message}"); }
        }
    }

    static string? CopyOne(string dest, string rel, string content)
    {
        var target = Path.Combine(dest, rel.Replace('/', Path.DirectorySeparatorChar));
        var written = Written();
        if (File.Exists(target))
        {
            var current = Hash(File.ReadAllText(target));
            bool ours = written.TryGetValue(rel, out var last) && last == current;
            if (current == Hash(content)) { written[rel] = current; return null; }
            if (!ours) return $"{rel} was changed in Obsidian, so Orpheus didn't overwrite it. Copy your Obsidian edits into the Orpheus note (or delete the vault copy) to resume.";
        }
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, content, new UTF8Encoding(false));
        written[rel] = Hash(content);
        return null;
    }

    /// <summary>Removes a note's vault copy after it was deleted or renamed in Orpheus, unless it was edited in Obsidian.</summary>
    public static void Remove(string rel)
    {
        if (VaultFolder() is not { } dest) return;
        lock (Gate)
        {
            var target = Path.Combine(dest, rel.Replace('/', Path.DirectorySeparatorChar));
            var written = Written();
            try
            {
                if (File.Exists(target) && written.TryGetValue(rel, out var last) && Hash(File.ReadAllText(target)) == last)
                    File.Delete(target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            written.Remove(rel);
            SaveState();
        }
    }

    /// <summary>Copies every note (after turning the copy on, or from the Settings button). Returns (copied, skipped).</summary>
    public static (int Copied, int Skipped) CopyAll()
    {
        if (VaultFolder() is not { } dest) return (0, 0);
        int copied = 0;
        var skipped = new List<string>();
        lock (Gate)
        {
            foreach (var n in NotesStore.List())
            {
                try
                {
                    var content = File.ReadAllText(NotesStore.Resolve(n.Path));
                    if (CopyOne(dest, n.Path, content) is { } problem) skipped.Add(n.Path); else copied++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(n.Path); }
            }
            SaveState();
        }
        Report(skipped.Count == 0 ? null
            : $"{skipped.Count} note(s) weren't copied because they were changed in Obsidian: {string.Join(", ", skipped.Take(5))}{(skipped.Count > 5 ? "…" : "")}");
        return (copied, skipped.Count);
    }

    /// <summary>Forget what was written (after the vault or subfolder changes).</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            _written = new(StringComparer.OrdinalIgnoreCase);
            SaveState();
        }
    }

    static void Report(string? problem)
    {
        var s = ConfigService.Current.Notes;
        s.LastMirror = DateTime.Now;
        if (s.MirrorError == problem) return;
        s.MirrorError = problem;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(ConfigService.Save);
    }
}
