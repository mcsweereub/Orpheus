using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Orpheus.Agent;

namespace Orpheus.Services.Notes;

/// <summary>
/// Sharing the notes folder with Obsidian. A vault is just a folder of Markdown files, so Orpheus and Obsidian edit the
/// same files. Notes are only ever copied into a vault, never moved or overwritten if someone edited them there, and
/// Obsidian's own settings are never touched.
/// </summary>
public static class NotesVault
{
    public const string DefaultSubfolder = "Orpheus";

    /// <summary>What the old one-way copy (Orpheus to vault) remembered writing: note path to content hash.</summary>
    static string MirrorStatePath => Path.Combine(ConfigService.LocalDataDir, "notes-mirror.json");

    public static bool LooksLikeVault(string folder) => Directory.Exists(Path.Combine(folder, ".obsidian"));

    public static string OpenUri(string fullPath) => "obsidian://open?path=" + Uri.EscapeDataString(Path.GetFullPath(fullPath));

    /// <summary>Opens a file in Obsidian. Returns what went wrong, or null.</summary>
    public static string? Open(string fullPath)
    {
        const string Missing = "Obsidian isn't installed on this PC. Get it from obsidian.md, then open your notes folder in it as a vault.";
        try
        {
            using (var protocol = Registry.ClassesRoot.OpenSubKey("obsidian"))
                if (protocol == null) return Missing;
            Process.Start(new ProcessStartInfo(OpenUri(fullPath)) { UseShellExecute = true })?.Dispose();
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or System.Security.SecurityException) { return "Couldn't open Obsidian: " + ex.Message; }
    }

    /// <summary>
    /// Shares the current notes folder itself: nothing moves. Obsidian needs "Open folder as vault" once.
    /// </summary>
    public static void UseNotesFolder()
    {
        ConfigService.Current.Notes.Obsidian = true;
        ConfigService.Save();
    }

    /// <summary>
    /// Makes an existing vault the notes folder. Orpheus's notes are copied into <paramref name="subfolder"/>, where new
    /// notes from modules and Claude go too; the old folder is left as it is. Returns what happened, in a sentence or two.
    /// Throws <see cref="ArgumentException"/> for a vault that can't be used, and IO errors with nothing switched.
    /// </summary>
    public static string UseVault(string vault, string? subfolder)
    {
        vault = Full(vault);
        if (!Directory.Exists(vault)) throw new ArgumentException("That folder doesn't exist.");
        var sub = NotesStore.CleanFolder(subfolder);
        var home = Full(NotesStore.Home);
        var said = "";
        if (Same(vault, Full(NotesStore.Folder))) { } // the same vault, perhaps with another folder for new notes
        else if (Inside(home, vault) || Same(home, vault))
        {
            // The notes are already in the vault: keep them where they are.
            sub = Same(home, vault) ? "" : Path.GetRelativePath(vault, home).Replace('\\', '/');
            AgentJournal.RebaseNotes(sub);
        }
        else if (Inside(vault, home)) throw new ArgumentException("That vault is inside your notes folder. Choose the notes folder itself, or a vault elsewhere.");
        else
        {
            var dest = sub.Length == 0 ? vault : Path.Combine(vault, sub);
            if (Same(dest, home) || Inside(dest, home) || Inside(home, dest)) throw new ArgumentException("That folder overlaps your notes folder.");
            said = Summary(Bring(home, dest, ReadMirrorState()), home);
            AgentJournal.RebaseNotes(sub);
        }
        Switch(vault, sub);
        return $"Your vault is now the notes folder. {said}".Trim();
    }

    static void Switch(string vault, string sub)
    {
        var s = ConfigService.Current.Notes;
        s.Folder = vault;
        s.Subfolder = sub;
        s.Obsidian = true;
        s.ObsidianVault = "";
        if (sub.Length > 0) s.ObsidianSubfolder = sub;
        ConfigService.Save();
        try { File.Delete(MirrorStatePath); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Moves someone who used the old one-way copy onto the shared folder: the vault becomes the notes folder. Returns
    /// what happened, or null if there was nothing to do. If it can't finish, nothing is switched and it tries again
    /// next time Orpheus starts.
    /// </summary>
    public static string? MigrateMirror()
    {
        var s = ConfigService.Current.Notes;
        if (string.IsNullOrWhiteSpace(s.ObsidianVault)) return null;
        try
        {
            if (!Directory.Exists(s.ObsidianVault))
                return $"Your Obsidian vault ({s.ObsidianVault}) can't be found, so your notes are still in {NotesStore.Folder}. Orpheus will move them into the vault when it's back.";
            var vault = Full(s.ObsidianVault);
            if (Inside(vault, Full(NotesStore.Folder))) { s.ObsidianVault = ""; s.Obsidian = true; ConfigService.Save(); return null; }
            var said = UseVault(vault, s.ObsidianSubfolder);
            return "The one-way copy to Obsidian has been replaced by sharing one folder. " + said;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return $"Couldn't move your notes into the Obsidian vault yet ({ex.Message}). They're still in {NotesStore.Folder}; Orpheus will try again next time.";
        }
    }

    static Dictionary<string, string> ReadMirrorState()
    {
        try
        {
            if (File.Exists(MirrorStatePath) && JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(MirrorStatePath)) is { } d)
                return new(d, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException) { } // unreadable: every difference is then kept both ways
        return new(StringComparer.OrdinalIgnoreCase);
    }

    static string Summary((int Copied, List<string> Beside) r, string from)
    {
        var text = $"Copied {r.Copied} file(s); the originals are still in {from}.";
        if (r.Beside.Count > 0)
            text += $" {r.Beside.Count} differed from what was in the vault, so the vault's version was kept and yours is beside it: "
                + string.Join(", ", r.Beside.Take(5)) + (r.Beside.Count > 5 ? "…" : "") + ".";
        return text;
    }

    /// <summary>
    /// Copies every file in <paramref name="source"/> to <paramref name="dest"/> without losing either side. A file that
    /// differs is replaced only if it is still exactly what Orpheus last copied there (<paramref name="written"/>).
    /// </summary>
    static (int Copied, List<string> Beside) Bring(string source, string dest, Dictionary<string, string> written)
    {
        int copied = 0;
        var beside = new List<string>();
        if (!Directory.Exists(source)) return (0, beside);
        HashSet<string>? there = null;
        foreach (var file in Directory.EnumerateFiles(source, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 }).ToList())
        {
            var rel = Path.GetRelativePath(source, file).Replace('\\', '/');
            if (rel.Split('/').Any(p => p.StartsWith('.')) || rel.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(dest, rel);
            var mine = Hash(file);
            written.TryGetValue(rel, out var last);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!File.Exists(target))
            {
                // Copied before, then renamed or moved in Obsidian: don't bring the old name back.
                there ??= Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories).Select(Hash).ToHashSet();
                if (last == mine && there.Contains(mine)) continue;
                File.Copy(file, target);
                copied++;
                continue;
            }
            var theirs = Hash(target);
            if (theirs == mine || last == mine) continue;       // the same, or only edited in Obsidian
            if (last == theirs) { File.Copy(file, target, overwrite: true); copied++; continue; } // only edited in Orpheus
            var stem = target[..^Path.GetExtension(target).Length] + " (from Orpheus)";
            var other = stem + Path.GetExtension(target);
            for (int n = 2; File.Exists(other) && Hash(other) != mine; n++) other = $"{stem} {n}{Path.GetExtension(target)}";
            if (File.Exists(other)) continue;                    // already put there by an earlier try
            File.Copy(file, other);
            copied++;
            beside.Add(Path.GetRelativePath(dest, other).Replace('\\', '/'));
        }
        return (copied, beside);
    }

    /// <summary>Notes are compared as text (line endings aside), as the old copy did; other files byte for byte.</summary>
    static string Hash(string path) => Convert.ToHexString(SHA256.HashData(path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
        ? Encoding.UTF8.GetBytes(File.ReadAllText(path).Replace("\r\n", "\n"))
        : File.ReadAllBytes(path)));

    static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    static bool Inside(string path, string folder) => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
