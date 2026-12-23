using System.IO;
using System.Runtime.InteropServices;
using Orpheus.Services;

namespace Orpheus.Sessions;

/// <summary>
/// Keeps the Claude conversations in your projects for a year after you last used them. Claude Code clears its own files after
/// 30 days; Orpheus holds on to a second name for the same file (a hard link, so it takes no extra space until Claude Code
/// lets go of its one), and gives it back when you open the conversation. Works on files: call it off the UI thread.
/// </summary>
public static class SessionArchive
{
    public static readonly TimeSpan Keep = TimeSpan.FromDays(365);
    public static string Folder => Path.Combine(ConfigService.LocalDataDir, "sessions");
    static readonly object Gate = new();

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateHardLinkW(string name, string existing, IntPtr security);

    static string PathFor(Guid id) => Path.Combine(Folder, id + ".jsonl");

    /// <summary>The kept copy of a conversation, or null.</summary>
    public static string? File(string id) => Guid.TryParse(id, out var g) && System.IO.File.Exists(PathFor(g)) ? PathFor(g) : null;

    /// <summary>Holds on to every Claude conversation in a project, and lets go of any not used for a year.</summary>
    public static void Update(IEnumerable<string> projectKeys)
    {
        lock (Gate)
        {
            var wanted = projectKeys.Where(SessionIndex.IsClaude).Select(SessionIndex.IdOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in wanted)
                if (Guid.TryParse(id, out var g) && SessionIndex.LiveFile(id) is { } live) Hold(live, PathFor(g));
            if (!Directory.Exists(Folder)) return;
            foreach (var f in Directory.GetFiles(Folder, "*.jsonl"))
                try
                {
                    var info = new FileInfo(f);
                    var id = Path.GetFileNameWithoutExtension(f);
                    if (DateTime.UtcNow - info.LastWriteTimeUtc > Keep || (!wanted.Contains(id) && SessionIndex.LiveFile(id) != null)) info.Delete();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static void Hold(string live, string kept)
    {
        try
        {
            FileInfo a = new(live), b = new(kept);
            if (DateTime.UtcNow - a.LastWriteTimeUtc > Keep) return;
            if (b.Exists && a.Length == b.Length && a.LastWriteTimeUtc == b.LastWriteTimeUtc) return; // the same file, or an exact copy
            Directory.CreateDirectory(Folder);
            // Made beside it first, so there's never a moment with nothing kept.
            var fresh = kept + ".new";
            System.IO.File.Delete(fresh);
            if (!CreateHardLinkW(fresh, live, IntPtr.Zero))
            {
                if (b.Exists && DateTime.UtcNow - b.LastWriteTimeUtc < TimeSpan.FromMinutes(30)) return; // a real copy (another disk): not every time
                System.IO.File.Copy(live, fresh);
            }
            System.IO.File.Move(fresh, kept, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Gives a conversation Claude Code has cleared back to it, so it can be carried on in its folder.</summary>
    public static void GiveBack(string id, string folder)
    {
        if (SessionIndex.LiveFile(id) != null || File(id) is not { } kept) return;
        lock (Gate)
            try
            {
                var dir = Path.Combine(SessionIndex.Root, SessionIndex.FolderName(folder));
                Directory.CreateDirectory(dir);
                System.IO.File.SetLastWriteTimeUtc(kept, DateTime.UtcNow); // or Claude Code would clear it again as it starts
                var live = Path.Combine(dir, Path.GetFileName(kept));
                if (!CreateHardLinkW(live, kept, IntPtr.Zero)) System.IO.File.Copy(kept, live);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Moves a conversation to the Recycle Bin. Returns what went wrong, or null.</summary>
    public static string? Delete(string id)
    {
        if (!Guid.TryParse(id, out var g)) return "That isn't a Claude session.";
        lock (Gate)
            try
            {
                var live = SessionIndex.LiveFile(id);
                var kept = File(id);
                if ((live ?? kept) is { } main) Bin(main, false);
                if (live != null)
                {
                    if (kept != null) System.IO.File.Delete(kept);
                    // Its sub-tasks and long tool results, if it had any.
                    var extra = Path.Combine(Path.GetDirectoryName(live)!, g.ToString());
                    if (Directory.Exists(extra)) Bin(extra, true);
                }
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException) { return ex.Message; }
    }

    static void Bin(string path, bool folder)
    {
        const Microsoft.VisualBasic.FileIO.UIOption ui = Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs;
        const Microsoft.VisualBasic.FileIO.RecycleOption bin = Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin;
        if (folder) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(path, ui, bin); else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path, ui, bin);
    }
}
