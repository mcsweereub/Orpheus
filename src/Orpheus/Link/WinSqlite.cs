using System.IO;
using System.Runtime.InteropServices;

namespace Orpheus.Link;

/// <summary>
/// The few SQLite calls the link needs, using the SQLite that ships with Windows (winsqlite3.dll), so Orpheus
/// keeps having no third-party dependencies. Copies are made with SQLite's online backup API: always one
/// consistent state of the database, including anything still in its write-ahead log.
/// </summary>
public static class WinSqlite
{
    const string Dll = "winsqlite3.dll";
    const int Ok = 0, Busy = 5, Locked = 6, Row = 100, Done = 101;
    const int ReadOnly = 1, ReadWrite = 2, Create = 4;

    static readonly byte[] Magic = "SQLite format 3\0"u8.ToArray();

    /// <summary>Whether a file is a SQLite database, by its header (whatever its extension).</summary>
    public static bool IsDatabase(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var head = new byte[16];
        return f.ReadAtLeast(head, 16, throwOnEndOfStream: false) == 16 && head.AsSpan().SequenceEqual(Magic);
    }

    /// <summary>Copies a database to a new file with the online backup API.</summary>
    public static void Backup(string source, string destination)
    {
        if (File.Exists(destination)) throw new IOException($"{destination} already exists.");
        var src = Open(source, ReadWrite);
        try
        {
            var dst = Open(destination, ReadWrite | Create);
            try
            {
                var b = sqlite3_backup_init(dst, "main", src, "main");
                if (b == IntPtr.Zero) throw Error(dst, "copying the database");
                var until = Environment.TickCount64 + 10_000;
                int rc;
                while ((rc = sqlite3_backup_step(b, -1)) is Busy or Locked && Environment.TickCount64 < until) Thread.Sleep(50);
                int end = sqlite3_backup_finish(b);
                if (rc != Done || end != Ok) throw new IOException($"SQLite couldn't copy {Path.GetFileName(source)} (code {(rc != Done ? rc : end)}).");
            }
            finally { sqlite3_close_v2(dst); }
        }
        finally { sqlite3_close_v2(src); }
    }

    /// <summary>Null when PRAGMA integrity_check says "ok", otherwise its first complaint.</summary>
    public static string? IntegrityProblem(string path)
    {
        try
        {
            var r = Scalar(path, "PRAGMA integrity_check(1)");
            return r == "ok" ? null : r ?? "no answer";
        }
        catch (IOException ex) { return ex.Message; }
    }

    /// <summary>Runs one statement and returns the first column of its first row, if any.</summary>
    public static string? Scalar(string path, string sql)
    {
        var db = Open(path, ReadWrite);
        try
        {
            if (sqlite3_prepare_v2(db, sql, -1, out var st, IntPtr.Zero) != Ok) throw Error(db, "reading the database");
            try
            {
                int rc = sqlite3_step(st);
                if (rc == Done) return null;
                if (rc != Row) throw Error(db, "reading the database");
                return Marshal.PtrToStringUTF8(sqlite3_column_text(st, 0));
            }
            finally { sqlite3_finalize(st); }
        }
        finally { sqlite3_close_v2(db); }
    }

#if DEBUG
    /// <summary>Tests only: creates or changes a scratch database.</summary>
    public static void Exec(string path, string sql)
    {
        var db = Open(path, ReadWrite | Create);
        try { if (sqlite3_exec(db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != Ok) throw Error(db, "changing the database"); }
        finally { sqlite3_close_v2(db); }
    }

    /// <summary>Tests only: keeps a connection open with changes still in the write-ahead log.</summary>
    public static IDisposable HoldOpen(string path, string sql)
    {
        var db = Open(path, ReadWrite | Create);
        if (sqlite3_exec(db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != Ok) throw Error(db, "changing the database");
        return new Held(db);
    }

    sealed class Held(IntPtr db) : IDisposable { public void Dispose() => sqlite3_close_v2(db); }
#endif

    static IntPtr Open(string path, int flags)
    {
        int rc = sqlite3_open_v2(path, out var db, flags, IntPtr.Zero);
        if (rc != Ok && (flags & Create) == 0)
        {
            sqlite3_close_v2(db);
            rc = sqlite3_open_v2(path, out db, ReadOnly, IntPtr.Zero);
        }
        if (rc != Ok)
        {
            sqlite3_close_v2(db);
            throw new IOException($"SQLite couldn't open {Path.GetFileName(path)} (code {rc}).");
        }
        sqlite3_busy_timeout(db, 5000);
        return db;
    }

    static IOException Error(IntPtr db, string doing) =>
        new($"SQLite had a problem {doing}: {Marshal.PtrToStringUTF8(sqlite3_errmsg(db))}");

    [DllImport(Dll)] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Dll)] static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Dll)] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
    [DllImport(Dll)] static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Dll)] static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out IntPtr stmt, IntPtr tail);
    [DllImport(Dll)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Dll)] static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
    [DllImport(Dll)] static extern int sqlite3_finalize(IntPtr stmt);
    [DllImport(Dll)] static extern IntPtr sqlite3_backup_init(IntPtr dst, [MarshalAs(UnmanagedType.LPUTF8Str)] string dstName, IntPtr src, [MarshalAs(UnmanagedType.LPUTF8Str)] string srcName);
    [DllImport(Dll)] static extern int sqlite3_backup_step(IntPtr backup, int pages);
    [DllImport(Dll)] static extern int sqlite3_backup_finish(IntPtr backup);
#if DEBUG
    [DllImport(Dll)] static extern int sqlite3_exec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr cb, IntPtr arg, IntPtr err);
#endif
}
