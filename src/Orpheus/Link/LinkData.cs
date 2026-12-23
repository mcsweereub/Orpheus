using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Orpheus.Link;

/// <summary>What .orpheus-link.json in a module's data folder says about that copy of the data.</summary>
public sealed class LinkMeta
{
    /// <summary>Goes up by one each time the data is found changed. 0 = nothing here yet.</summary>
    public long Version { get; set; }
    /// <summary>The name of the PC that made this version.</summary>
    public string LastPc { get; set; } = "";
    public string Hash { get; set; } = "";
    /// <summary>For each other PC (by its link id): its version that this copy already takes into account.</summary>
    public Dictionary<string, long> SyncedFrom { get; set; } = new();
}

public sealed class SnapshotFile
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Sha { get; set; } = "";
    public DateTime Modified { get; set; }
}

/// <summary>meta.json inside a snapshot zip.</summary>
public sealed class SnapshotMeta
{
    public string Module { get; set; } = "";
    public string Folder { get; set; } = "";
    public long Version { get; set; }
    public string LastPc { get; set; } = "";
    public string Hash { get; set; } = "";
    public Dictionary<string, long> SyncedFrom { get; set; } = new();
    public List<SnapshotFile> Files { get; set; } = new();
}

/// <summary>
/// Everything the link does to files: listing a data folder (never secrets), hashing it, packing a consistent
/// snapshot, checking a received one, backing up, and swapping a new copy in. No networking and no UI.
/// </summary>
public static partial class LinkData
{
    public const string MetaFile = ".orpheus-link.json";
    public const int KeepBackups = 5;
    const int MaxFiles = 200_000;
    const string DataPrefix = "data/";

    public static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower, WriteIndented = true };

    [GeneratedRegex(@"^\.[A-Za-z0-9-]+_data$")] private static partial Regex DataFolderRegex();

    // One path segment (folder or file name) that looks like a secret. Deliberately broad: a file left out only
    // means it stays where it is on each PC.
    [GeneratedRegex(@"^\.env($|[._-])|\.env$|\.(pem|key|pfx|p12|p8|ppk|jks|keystore|kdbx|gpg|asc)$|^id_(rsa|dsa|ecdsa|ed25519)" +
                    @"|^\.(ssh|gnupg|aws|azure|npmrc|pypirc|git-credentials)$|^[._]?netrc$|^auth\.json$|tokens?\.(json|txt|dat|bin|ya?ml)$" +
                    @"|(^|[._\- ])(tokens?|secrets?|credentials?|passwords?|passwd|api[_-]?keys?|private[_-]?keys?|cookies?)([._\- ]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretRegex();

    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceNameRegex();

    public static bool IsDataFolderName(string name) => name.Length <= 80 && DataFolderRegex().IsMatch(name);

    /// <summary>Whether any part of a relative path looks like it holds a secret.</summary>
    public static bool IsSecret(string rel) => rel.Split('/', '\\').Any(s => SecretRegex().IsMatch(s));

    /// <summary>A module's data folder: ".something_data" directly in its project (".&lt;id&gt;_data" first if there are several).</summary>
    public static string? FindFolder(string project, string id)
    {
        if (!Directory.Exists(project)) return null;
        var found = Directory.EnumerateDirectories(project).Where(d => IsDataFolderName(Path.GetFileName(d)))
            .OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
        return found.FirstOrDefault(d => Path.GetFileName(d).Equals($".{id}_data", StringComparison.OrdinalIgnoreCase)) ?? found.FirstOrDefault();
    }

    // ---------- listing ----------

    /// <summary>
    /// The files that sync, as (relative path with /, full path), and those left out as secrets. A database's
    /// -wal, -shm and -journal files are not listed (the copy of the database includes them) unless <paramref name="raw"/>.
    /// Links and junctions are refused: following one could leave the data folder.
    /// </summary>
    public static (List<(string Rel, string Full)> Files, List<(string Rel, string Full)> Secrets) List(string folder, bool raw = false)
    {
        var files = new List<(string, string)>();
        var secrets = new List<(string, string)>();
        void Walk(string dir)
        {
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos())
            {
                var rel = Path.GetRelativePath(folder, e.FullName).Replace('\\', '/');
                if (e.LinkTarget != null) throw new IOException($"The data folder contains a link ({rel}), so it isn't synced.");
                if (e is DirectoryInfo) { Walk(e.FullName); continue; }
                if (rel == MetaFile || rel.StartsWith(MetaFile + ".", StringComparison.Ordinal)) continue;
                if (IsSecret(rel)) { secrets.Add((rel, e.FullName)); continue; }
                if (IsSidecar(e.FullName) && !(raw && !rel.EndsWith("-shm", StringComparison.Ordinal))) continue;
                files.Add((rel, e.FullName));
                if (files.Count > MaxFiles) throw new IOException("The data folder has too many files to sync.");
            }
        }
        if (IsLink(folder)) throw new IOException("The data folder is a link, so it isn't synced.");
        Walk(folder);
        files.Sort((a, b) => string.CompareOrdinal(a.Item1, b.Item1));
        return (files, secrets);
    }

    static bool IsLink(string dir) => new DirectoryInfo(dir).LinkTarget != null;

    static bool IsSidecar(string path)
    {
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            if (path.EndsWith(suffix, StringComparison.Ordinal) && path[..^suffix.Length] is var main && File.Exists(main))
                return WinSqlite.IsDatabase(main) || new FileInfo(main).Length == 0;
        return false;
    }

    /// <summary>A cheap signature (names, sizes, times): if it hasn't changed there's no need to hash the contents again.</summary>
    public static string Fingerprint(string folder)
    {
        var sb = new StringBuilder();
        foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).OrderBy(f => f.FullName, StringComparer.Ordinal))
            if (!f.Name.StartsWith(MetaFile, StringComparison.Ordinal) && !f.Name.EndsWith("-shm", StringComparison.Ordinal))
                sb.Append(f.FullName).Append('|').Append(f.Length).Append('|').Append(f.LastWriteTimeUtc.Ticks).Append('\n');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    // ---------- hashing ----------

    /// <summary>
    /// SHA-256 of a file. For a database, the header fields that change without the data changing (journal mode,
    /// change counters, the SQLite version that wrote it) count as zero, so the same data hashes the same on both PCs.
    /// </summary>
    public static string HashFile(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[1 << 16];
        bool first = true;
        int n;
        while ((n = f.ReadAtLeast(buf, buf.Length, throwOnEndOfStream: false)) > 0)
        {
            if (first && n >= 100 && buf.AsSpan(0, 16).SequenceEqual("SQLite format 3\0"u8))
            {
                buf.AsSpan(18, 2).Clear();
                buf.AsSpan(24, 4).Clear();
                buf.AsSpan(40, 4).Clear();
                buf.AsSpan(92, 8).Clear();
            }
            first = false;
            h.AppendData(buf, 0, n);
        }
        return Convert.ToHexString(h.GetHashAndReset());
    }

    public static string CombineHash(IEnumerable<(string Rel, string Sha)> files)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var len = new byte[4];
        foreach (var (rel, sha) in files.OrderBy(f => f.Rel, StringComparer.Ordinal))
        {
            var b = Encoding.UTF8.GetBytes(rel);
            BinaryPrimitives.WriteInt32LittleEndian(len, b.Length);
            h.AppendData(len);
            h.AppendData(b);
            h.AppendData(Encoding.ASCII.GetBytes(sha));
        }
        return Convert.ToHexString(h.GetHashAndReset());
    }

    /// <summary>The hash, size and last change of a data folder. Databases with a write-ahead log are hashed from a consistent copy.</summary>
    public static (string Hash, int Files, long Bytes, DateTime Modified) Measure(string folder, string tempDir)
    {
        var (files, _) = List(folder);
        var hashes = new List<(string, string)>();
        long bytes = 0;
        var modified = DateTime.MinValue;
        foreach (var (rel, full) in files)
        {
            string sha;
            if (HasPending(full))
            {
                Directory.CreateDirectory(tempDir);
                var tmp = Path.Combine(tempDir, Guid.NewGuid().ToString("N"));
                try { WinSqlite.Backup(full, tmp); sha = HashFile(tmp); }
                finally { TryDelete(tmp); }
            }
            else sha = HashFile(full);
            hashes.Add((rel, sha));
            var info = new FileInfo(full);
            bytes += info.Length;
            if (info.LastWriteTimeUtc > modified) modified = info.LastWriteTimeUtc;
        }
        return (CombineHash(hashes), files.Count, bytes, modified);
    }

    static bool HasPending(string db) =>
        (new FileInfo(db + "-wal") is { Exists: true, Length: > 0 } || new FileInfo(db + "-journal") is { Exists: true, Length: > 0 }) && WinSqlite.IsDatabase(db);

    // ---------- .orpheus-link.json ----------

    public static LinkMeta ReadMeta(string folder)
    {
        try
        {
            var p = Path.Combine(folder, MetaFile);
            if (File.Exists(p) && new FileInfo(p).Length < 256 * 1024 && JsonSerializer.Deserialize<LinkMeta>(File.ReadAllText(p), Json) is { } m)
            {
                m.SyncedFrom ??= new();
                m.Hash ??= "";
                m.LastPc ??= "";
                m.Version = Math.Max(0, m.Version);
                return m;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { }
        return new LinkMeta();
    }

    public static void WriteMeta(string folder, LinkMeta m)
    {
        var p = Path.Combine(folder, MetaFile);
        File.WriteAllText(p + ".tmp", JsonSerializer.Serialize(m, Json));
        File.Move(p + ".tmp", p, true);
    }

    // ---------- snapshots ----------

    /// <summary>Packs a consistent copy of the folder. Every database goes through SQLite's backup API; other files are copied as they are.</summary>
    public static SnapshotMeta CreateSnapshot(string folder, string module, LinkMeta meta, string zipPath, string tempDir)
    {
        Directory.CreateDirectory(tempDir);
        var (files, _) = List(folder);
        var snap = new SnapshotMeta
        {
            Module = module, Folder = Path.GetFileName(folder), Version = meta.Version, LastPc = meta.LastPc, SyncedFrom = new(meta.SyncedFrom),
        };
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        {
            foreach (var (rel, full) in files)
            {
                var source = full;
                var modified = File.GetLastWriteTimeUtc(full);
                string? tmp = null;
                try
                {
                    if (WinSqlite.IsDatabase(full))
                    {
                        source = tmp = Path.Combine(tempDir, Guid.NewGuid().ToString("N"));
                        WinSqlite.Backup(full, tmp);
                    }
                    var entry = zip.CreateEntry(DataPrefix + rel, CompressionLevel.Fastest);
                    using (var src = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var dst = entry.Open()) src.CopyTo(dst);
                    snap.Files.Add(new SnapshotFile { Path = rel, Size = new FileInfo(source).Length, Sha = HashFile(source), Modified = modified });
                }
                finally { if (tmp != null) TryDelete(tmp); }
            }
            snap.Hash = CombineHash(snap.Files.Select(f => (f.Path, f.Sha)));
            using var w = zip.CreateEntry("meta.json").Open();
            JsonSerializer.Serialize(w, snap, Json);
        }
        return snap;
    }

    /// <summary>
    /// Unpacks a received snapshot into a new folder and checks it: safe names, no secrets, every file's size and
    /// SHA-256, and PRAGMA integrity_check on every database. Throws InvalidDataException if anything is wrong.
    /// </summary>
    public static SnapshotMeta ExtractVerified(string zipPath, string dest, string module)
    {
        using var zip = OpenZip(zipPath);
        var metaEntry = zip.GetEntry("meta.json") ?? throw new InvalidDataException("The copy has no description (meta.json).");
        if (metaEntry.Length > 64 * 1024 * 1024) throw new InvalidDataException("The copy's description is too large.");
        SnapshotMeta snap;
        try
        {
            using var s = metaEntry.Open();
            snap = JsonSerializer.Deserialize<SnapshotMeta>(s, Json) ?? throw new InvalidDataException("The copy's description is empty.");
        }
        catch (JsonException ex) { throw new InvalidDataException("The copy's description can't be read.", ex); }
        if (snap.Files == null || snap.SyncedFrom == null || snap.Module != module || !IsDataFolderName(snap.Folder ?? "") || snap.Version <= 0)
            throw new InvalidDataException("The copy isn't for this module.");
        if (snap.Files.Count is 0 or > MaxFiles || snap.Files.Any(f => f.Path == null || f.Size < 0)) throw new InvalidDataException("The copy's file list is wrong.");
        if (zip.Entries.Count != snap.Files.Count + 1) throw new InvalidDataException("The copy has files that aren't in its list.");
        CheckSpace(dest, snap.Files.Sum(f => f.Size));

        foreach (var f in snap.Files)
        {
            var target = SafeTarget(dest, f.Path);
            var entry = zip.GetEntry(DataPrefix + f.Path) ?? throw new InvalidDataException($"{f.Path} is missing from the copy.");
            Unpack(entry, target, f.Size);
            if (!string.Equals(HashFile(target), f.Sha, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"{f.Path} arrived damaged.");
        }
        if (CombineHash(snap.Files.Select(f => (f.Path, f.Sha))) != snap.Hash) throw new InvalidDataException("The copy doesn't match its own checksum.");
        CheckDatabases(dest);
        foreach (var f in snap.Files) SetTime(Path.Combine(dest, f.Path), f.Modified);
        return snap;
    }

    static ZipArchive OpenZip(string path)
    {
        try { return ZipFile.OpenRead(path); }
        catch (InvalidDataException ex) { throw new InvalidDataException("The copy isn't a complete zip file.", ex); }
    }

    static void CheckDatabases(string folder)
    {
        foreach (var (rel, full) in List(folder).Files)
        {
            if (!WinSqlite.IsDatabase(full)) continue;
            if (WinSqlite.IntegrityProblem(full) is { } problem) throw new InvalidDataException($"The database {rel} failed its integrity check: {problem}");
        }
    }

    /// <summary>The full path for a file named in a zip, refusing anything that could land outside the folder or is a secret.</summary>
    static string SafeTarget(string dest, string rel)
    {
        bool bad = rel.Length is 0 or > 1000 || rel.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|']) >= 0 || rel.Any(char.IsControl) ||
                   rel.Split('/').Any(s => s.Length == 0 || s is "." or ".." || s.EndsWith('.') || s.EndsWith(' ') || DeviceNameRegex().IsMatch(s));
        if (bad) throw new InvalidDataException("The copy contains an unsafe file name.");
        if (IsSecret(rel) || rel.StartsWith(MetaFile, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"The copy contains a file that never syncs ({rel}).");
        var full = Path.GetFullPath(Path.Combine(dest, rel));
        if (!full.StartsWith(Path.GetFullPath(dest).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The copy contains an unsafe file name.");
        return full;
    }

    static void Unpack(ZipArchiveEntry entry, string target, long size)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var src = entry.Open();
        using var dst = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
        var buf = new byte[1 << 16];
        long total = 0;
        int n;
        while ((n = src.Read(buf)) > 0)
        {
            if ((total += n) > size) throw new InvalidDataException("A file in the copy is bigger than it says.");
            dst.Write(buf, 0, n);
        }
        if (total != size) throw new InvalidDataException("A file in the copy is shorter than it says.");
    }

    static void SetTime(string file, DateTime utc)
    {
        try { File.SetLastWriteTimeUtc(file, utc); }
        catch (Exception ex) when (ex is IOException or ArgumentOutOfRangeException or UnauthorizedAccessException) { }
    }

    public static void CheckSpace(string path, long bytes)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!);
        if (drive.AvailableFreeSpace < bytes + 500L * 1024 * 1024) throw new IOException("There isn't enough free disk space for the copy.");
    }

    // ---------- backups ----------

    /// <summary>
    /// Zips a stopped module's folder as it is (databases with their write-ahead logs; never secrets) and keeps
    /// the newest five. Returns null if there's nothing to back up.
    /// </summary>
    public static string? Backup(string? folder, string backupDir, long version)
    {
        if (folder == null || !Directory.Exists(folder)) return null;
        var (files, _) = List(folder, raw: true);
        if (files.Count == 0) return null;
        Directory.CreateDirectory(backupDir);
        var path = Path.Combine(backupDir, BackupName(version, null));
        var tmp = path + ".partial";
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
            foreach (var (rel, full) in files) zip.CreateEntryFromFile(full, DataPrefix + rel, CompressionLevel.Fastest);
        using (var check = ZipFile.OpenRead(tmp))
            if (check.Entries.Count != files.Count) throw new IOException("The backup is incomplete.");
        File.Move(tmp, path);
        Rotate(backupDir);
        return path;
    }

    /// <summary>Files another PC's copy (already downloaded) with this module's backups.</summary>
    public static string AddToBackups(string zipPath, string backupDir, long version, string pc)
    {
        Directory.CreateDirectory(backupDir);
        var path = Path.Combine(backupDir, BackupName(version, pc));
        File.Copy(zipPath, path);
        Rotate(backupDir);
        return path;
    }

    static string BackupName(long version, string? pc) =>
        $"{DateTime.Now:yyyy-MM-dd-HHmmss-fff}-v{version}{(pc == null ? "" : "-from-" + string.Concat(pc.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-')))}.zip";

    static void Rotate(string backupDir)
    {
        foreach (var old in new DirectoryInfo(backupDir).GetFiles("*.zip").OrderByDescending(f => f.Name, StringComparer.Ordinal).Skip(KeepBackups)) TryDelete(old.FullName);
        foreach (var partial in Directory.GetFiles(backupDir, "*.partial")) TryDelete(partial);
    }

    /// <summary>Unpacks one of this PC's own backups into a new folder, checking its databases.</summary>
    public static void ExtractBackup(string zipPath, string dest)
    {
        using (var zip = OpenZip(zipPath))
        {
            var entries = zip.Entries.Where(e => e.FullName.StartsWith(DataPrefix, StringComparison.Ordinal)).ToList();
            if (entries.Count == 0) throw new InvalidDataException("There's no module data in that backup.");
            CheckSpace(dest, entries.Sum(e => e.Length));
            foreach (var e in entries) Unpack(e, SafeTarget(dest, e.FullName[DataPrefix.Length..]), e.Length);
        }
        CheckDatabases(dest);
    }

    // ---------- swapping a new copy in ----------

    /// <summary>
    /// Replaces a data folder with a prepared one by renaming (all or nothing). This PC's own secret files move
    /// across first, because they never sync. If anything fails the old folder is put back.
    /// </summary>
    /// <param name="parking">Where the old folder waits meanwhile; if Orpheus dies in between, <see cref="Recover"/> puts it back.</param>
    public static void Swap(string folder, string staged, string parking)
    {
        bool had = Directory.Exists(folder);
        if (had)
        {
            CheckNotInUse(folder);
            var secrets = List(folder).Secrets;
            foreach (var (rel, full) in secrets)
            {
                var to = Path.Combine(staged, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(full, to, true);
            }
            DeleteFolder(parking);
            Directory.CreateDirectory(Path.GetDirectoryName(parking)!);
            Rename(folder, parking);
        }
        try { Rename(staged, folder); }
        catch
        {
            if (had) Rename(parking, folder);
            throw;
        }
        if (had) DeleteFolder(parking);
    }

    /// <summary>Puts a folder back that was left parked when Orpheus stopped in the middle of a swap.</summary>
    public static void Recover(string project, string parkingRoot)
    {
        if (!Directory.Exists(parkingRoot)) return;
        foreach (var parked in Directory.GetDirectories(parkingRoot))
        {
            var name = Path.GetFileName(parked);
            if (!IsDataFolderName(name)) continue;
            var home = Path.Combine(project, name);
            if (Directory.Exists(home)) DeleteFolder(parked);
            else Rename(parked, home);
        }
    }

    /// <summary>Throws if any program has a file in the folder open (a module left running outside Orpheus, say).</summary>
    public static void CheckNotInUse(string? folder)
    {
        if (folder == null) return;
        var (files, secrets) = List(folder, raw: true);
        foreach (var (rel, full) in files.Concat(secrets))
        {
            try { using var f = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (IOException) { throw new IOException($"{rel} is in use by another program."); }
        }
    }

    /// <summary>A virus scanner or indexer can hold a folder for a moment, so renames get a few tries.</summary>
    static void Rename(string from, string to)
    {
        for (int i = 0; ; i++)
        {
            try { Directory.Move(from, to); return; }
            catch (Exception ex) when (i < 8 && ex is IOException or UnauthorizedAccessException && i < 8) { Thread.Sleep(100 * (i + 1)); }
        }
    }

    public static void DeleteFolder(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} bytes",
    };
}
