using System.IO;
using System.Runtime.InteropServices;
using Orpheus.Modules;
using Orpheus.Services;

namespace Orpheus.Agent;

/// <summary>
/// Copies of a module's own data (its ".name_data" folder), taken just before Claude changes something in it, so the change
/// can be undone. SQLite databases are copied with SQLite's own backup, which is safe while the module is running.
/// </summary>
static class ModuleSnapshots
{
    const long Largest = 200L * 1024 * 1024;

    /// <summary>Night Shift's jobs keep writing whatever Orpheus does, so putting its data back would lose their work.</summary>
    static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase) { "nightshift" };

    /// <summary>Why this module's changes can't be undone, or null if they can.</summary>
    public static string? WhyNot(ModuleHost h)
    {
        if (Never.Contains(h.Entry.Id)) return $"{h.Entry.Name} keeps working by itself, so its data can't be put back.";
        var folders = BackupService.DataFolders(h.Entry);
        if (folders.Count == 0) return $"{h.Entry.Name} doesn't say where it keeps its data.";
        try
        {
            if (folders.Sum(f => new DirectoryInfo(f).EnumerateFiles("*", SearchOption.AllDirectories).Sum(x => x.Length)) > Largest)
                return $"{h.Entry.Name}'s data is too big to copy each time.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Its data couldn't be read: " + ex.Message; }
        return null;
    }

    /// <summary>Copies the module's data into <paramref name="to"/>. Returns what went wrong, or null.</summary>
    public static async Task<string?> Take(ModuleHost h, string to)
    {
        if (WhyNot(h) is { } why) return why;
        var folders = BackupService.DataFolders(h.Entry);
        try
        {
            await Task.Run(() => { foreach (var f in folders) CopyFolder(f, Path.Combine(to, Path.GetFileName(f)), live: true); });
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Clear(to);
            return "Its data couldn't be copied first: " + ex.Message;
        }
    }

    /// <summary>
    /// Replaces the module's data with the copy in <paramref name="from"/>, keeping what was there in <paramref name="keep"/>.
    /// The module is stopped meanwhile. All or nothing: if a file is in use, everything goes back where it was.
    /// </summary>
    public static async Task<string?> PutBack(ModuleHost h, string from, string keep, System.Windows.Window? owner)
    {
        if (!Directory.Exists(from)) return "The copy of its data has been cleared away.";
        var folders = BackupService.DataFolders(h.Entry).Where(f => Directory.Exists(Path.Combine(from, Path.GetFileName(f)))).ToList();
        if (folders.Count == 0) return "Its data folder isn't there any more.";
        bool ran = h.State is ModuleState.Running or ModuleState.Starting;
        if (ran) h.Stop("Stopped to put its data back.");
        string? error = await Task.Run(() => Swap(folders, from, keep));
        if (ran) await ModuleManager.StartAsync(h, owner);
        return error;
    }

    static string? Swap(List<string> folders, string from, string keep)
    {
        var fresh = keep + ".new";
        Clear(fresh);
        var moved = new List<(string From, string To)>();
        bool copying = false;
        try
        {
            foreach (var f in folders)
            {
                var aside = Path.Combine(fresh, Path.GetFileName(f));
                Directory.CreateDirectory(aside);
                foreach (var e in Directory.GetFileSystemEntries(f))
                {
                    var to = Path.Combine(aside, Path.GetFileName(e));
                    Move(e, to);
                    moved.Add((e, to));
                }
            }
            copying = true; // from here, everything in the folders is a copy
            foreach (var f in folders) CopyFolder(Path.Combine(from, Path.GetFileName(f)), f, live: false);
            Clear(keep);
            Directory.Move(fresh, keep);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (copying) foreach (var e in folders.SelectMany(Directory.GetFileSystemEntries)) Delete(e);
            bool all = true;
            foreach (var (a, b) in moved)
                try { Move(b, a); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { all = false; }
            if (!all) return $"Its data is in use by another program and couldn't all be put back. The rest of it is safe in {fresh}.";
            Clear(fresh);
            return "Its data is in use by another program, so nothing was changed. Close it and try again.";
        }
    }

    static void Delete(string entry)
    {
        try { if (Directory.Exists(entry)) Directory.Delete(entry, true); else File.Delete(entry); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A program that has just been stopped can hold its files for a moment longer.</summary>
    static void Move(string from, string to)
    {
        for (int i = 0; ; i++)
            try { if (Directory.Exists(from)) Directory.Move(from, to); else File.Move(from, to); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i < 12) { Thread.Sleep(250); }
    }

    static void CopyFolder(string from, string to, bool live)
    {
        Directory.CreateDirectory(to);
        foreach (var f in new DirectoryInfo(from).EnumerateFiles())
        {
            // A live database's side files belong to the running copy; the backup already includes what's in them.
            if (live && (f.Name.EndsWith("-wal") || f.Name.EndsWith("-shm") || f.Name.EndsWith("-journal")) && File.Exists(f.FullName[..f.FullName.LastIndexOf('-')])) continue;
            var target = Path.Combine(to, f.Name);
            if (live && IsSqlite(f.FullName)) Sqlite.Backup(f.FullName, target);
            else
            {
                using var a = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var b = File.Create(target);
                a.CopyTo(b);
            }
        }
        foreach (var d in new DirectoryInfo(from).EnumerateDirectories())
            if (d.LinkTarget == null) CopyFolder(d.FullName, Path.Combine(to, d.Name), live);
    }

    static bool IsSqlite(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[16];
        return s.ReadAtLeast(head, 16, false) == 16 && head.AsSpan().SequenceEqual("SQLite format 3\0"u8);
    }

    public static void Clear(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The SQLite that comes with Windows, for its online backup.</summary>
    static class Sqlite
    {
        const string Dll = "winsqlite3.dll";
        [DllImport(Dll)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out IntPtr db, int flags, IntPtr vfs);
        [DllImport(Dll)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport(Dll)] static extern IntPtr sqlite3_backup_init(IntPtr to, [MarshalAs(UnmanagedType.LPUTF8Str)] string toName, IntPtr from, [MarshalAs(UnmanagedType.LPUTF8Str)] string fromName);
        [DllImport(Dll)] static extern int sqlite3_backup_step(IntPtr backup, int pages);
        [DllImport(Dll)] static extern int sqlite3_backup_finish(IntPtr backup);
        [DllImport(Dll)] static extern int sqlite3_close(IntPtr db);
        const int ReadWrite = 2, Create = 4, Done = 101, Busy = 5, Locked = 6;

        public static void Backup(string from, string to)
        {
            IntPtr a = IntPtr.Zero, b = IntPtr.Zero;
            int result = -1;
            try
            {
                if ((result = sqlite3_open_v2(from, out a, ReadWrite, IntPtr.Zero)) != 0 || (result = sqlite3_open_v2(to, out b, ReadWrite | Create, IntPtr.Zero)) != 0)
                    throw new IOException($"its database couldn't be opened ({result})");
                sqlite3_busy_timeout(a, 5000);
                var backup = sqlite3_backup_init(b, "main", a, "main");
                if (backup == IntPtr.Zero) throw new IOException("its database couldn't be copied");
                for (int i = 0; (result = sqlite3_backup_step(backup, -1)) is Busy or Locked && i < 20; i++) Thread.Sleep(250);
                sqlite3_backup_finish(backup);
                if (result != Done) throw new IOException($"its database couldn't be copied ({result})");
            }
            finally
            {
                if (b != IntPtr.Zero) sqlite3_close(b);
                if (a != IntPtr.Zero) sqlite3_close(a);
            }
        }
    }
}
