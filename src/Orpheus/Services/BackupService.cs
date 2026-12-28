using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Orpheus.Modules;

namespace Orpheus.Services;

/// <summary>
/// Automatic backups as zip files: Orpheus's settings folder, your notes and, if chosen, each module's data folder
/// (the ".&lt;name&gt;_data" folder in its project). Runs on the schedule you pick and keeps the newest few.
/// The zips aren't encrypted. Everything stays on this PC unless you choose a synced folder as the destination.
/// </summary>
public static partial class BackupService
{
    public const string Prefix = "Orpheus-auto-";
    const string OldPrefix = "MyHub-auto-"; // backups made before the rename, still counted and pruned
    const long MaxFileBytes = 100L * 1024 * 1024; // big downloaded datasets aren't worth backing up

    public static readonly (string Key, string Label, TimeSpan? Every)[] Frequencies =
    {
        ("off", "Off", null),
        ("6h", "Every 6 hours", TimeSpan.FromHours(6)),
        ("daily", "Daily", TimeSpan.FromDays(1)),
        ("3d", "Every 3 days", TimeSpan.FromDays(3)),
        ("weekly", "Weekly", TimeSpan.FromDays(7)),
    };

    static DispatcherTimer? _timer;
    static bool _running;

    public static event Action? Changed;

    public static string DefaultFolder => Path.Combine(ConfigService.DataDir, "backups");
    public static string Folder => string.IsNullOrWhiteSpace(ConfigService.Current.Backup.Folder) ? DefaultFolder : ConfigService.Current.Backup.Folder;
    public static bool Running => _running;

    /// <summary>
    /// Whether a folder looks like one a cloud service uploads: inside one of OneDrive's folders (Windows names them in
    /// environment variables), or under a folder with a name OneDrive, Dropbox, Google Drive or iCloud gives its own.
    /// It only reads the path, so a synced folder that has been renamed isn't noticed.
    /// </summary>
    public static bool IsCloudSynced(string folder) =>
        IsCloudSynced(folder, new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }.Select(Environment.GetEnvironmentVariable));

    internal static bool IsCloudSynced(string folder, IEnumerable<string?> oneDriveRoots)
    {
        static string Normal(string p) => p.Replace('/', '\\').TrimEnd('\\') + "\\";
        var path = Normal(folder);
        return oneDriveRoots.Any(r => !string.IsNullOrWhiteSpace(r) && path.StartsWith(Normal(r), StringComparison.OrdinalIgnoreCase))
            || path.Split('\\').Any(name => SyncedName().IsMatch(name));
    }

    // "OneDrive - Company", "Dropbox (Company)" and "Company Dropbox" are what work accounts are given.
    // "My Drive" and "Shared drives" are the folders inside Google Drive's own drive letter.
    [GeneratedRegex(@"^(OneDrive( - .+)?|(.+ )?Dropbox|Dropbox \(.+\)|Google ?Drive|My Drive|Shared drives|iCloudDrive)$", RegexOptions.IgnoreCase)]
    private static partial Regex SyncedName();

    static TimeSpan? Interval => Frequencies.FirstOrDefault(f => f.Key == ConfigService.Current.Backup.Frequency).Every;

    public static DateTime? NextDue => Interval is { } every
        ? (ConfigService.Current.Backup.LastBackup is { } last ? last + every : DateTime.Now)
        : null;

    public static void Start()
    {
        if (_timer != null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
        _timer.Tick += (_, _) => _ = RunIfDue();
        _timer.Start();
        // Shortly after start-up rather than straight away, so it doesn't slow Orpheus opening.
        var once = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        once.Tick += (_, _) => { once.Stop(); _ = RunIfDue(); };
        once.Start();
    }

    static async Task RunIfDue()
    {
        if (NextDue is { } due && DateTime.Now >= due) await RunAsync();
    }

    /// <summary>Makes a backup now. Returns the zip's path, or null (the reason is in Backup.LastError).</summary>
    public static async Task<string?> RunAsync()
    {
        if (_running) return null;
        _running = true;
        Changed?.Invoke();
        var cfg = ConfigService.Current.Backup;
        ConfigService.Save();
        var folder = Folder;
        bool modules = cfg.IncludeModuleData;
        int keep = cfg.Keep;
        var moduleFolders = modules ? ModuleDataFolders() : new();
        string? path = null;
        string? error = null;
        try
        {
            path = await Task.Run(() => Write(folder, moduleFolders, keep));
        }
        catch (Exception ex) { error = ex.Message; }
        finally { _running = false; }

        if (error == null) { cfg.LastBackup = DateTime.Now; cfg.LastError = null; }
        else
        {
            cfg.LastError = error;
            NotificationCenter.Post("Backup failed", error + "\nOrpheus will try again at the next scheduled time.");
        }
        ConfigService.Save();
        Changed?.Invoke();
        return path;
    }

    /// <summary>Each module's data folder: ".something_data" directly inside its project folder.</summary>
    static List<(string Name, string Path)> ModuleDataFolders()
    {
        var list = new List<(string, string)>();
        foreach (var e in ConfigService.Current.Modules)
            foreach (var d in DataFolders(e)) list.Add(($"{e.Id}/{Path.GetFileName(d)}", d));
        return list;
    }

    public static List<string> DataFolders(Models.ModuleEntry e)
    {
        string project;
        try { project = ModuleManifest.Load(e.Folder).ProjectFolder; } catch { project = e.Folder; }
        return Directory.Exists(project) ? Directory.EnumerateDirectories(project).Where(d => DataDirRegex().IsMatch(Path.GetFileName(d))).ToList() : new();
    }

    [GeneratedRegex(@"^\.[A-Za-z0-9-]+_data$")] private static partial Regex DataDirRegex();

    static string Write(string folder, List<(string Name, string Path)> moduleFolders, int keep)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{Prefix}{DateTime.Now:yyyy-MM-dd-HHmmss}.zip");
        var tmp = path + ".partial";
        var skipped = new List<string>();
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            var backups = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            AddFolder(zip, ConfigService.DataDir, "orpheus", skipped, skip: p => (p.TrimEnd('\\') + "\\").StartsWith(backups, StringComparison.OrdinalIgnoreCase));
            foreach (var (name, dir) in moduleFolders) AddFolder(zip, dir, "modules/" + name, skipped);
            var notes = Notes.NotesStore.Folder;
            // In a vault you already had, its pictures and other attachments are yours to back up and can be very big:
            // take every note in it, and everything in Orpheus's own folder.
            var cfg = ConfigService.Current.Notes;
            bool partOfVault = cfg.Obsidian && Notes.NotesStore.Subfolder.Length > 0;
            if (Directory.Exists(notes))
                AddFolder(zip, notes, "notes", skipped, skip: p => (p.TrimEnd('\\') + "\\").StartsWith(backups, StringComparison.OrdinalIgnoreCase),
                    include: rel => !rel.StartsWith(".trash/", StringComparison.OrdinalIgnoreCase)
                        && (!partOfVault || rel.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || rel.EndsWith(".canvas", StringComparison.OrdinalIgnoreCase)
                            || rel.StartsWith(Notes.NotesStore.Subfolder + "/", StringComparison.OrdinalIgnoreCase)));
            var readme = zip.CreateEntry("README.txt");
            using var w = new StreamWriter(readme.Open());
            w.WriteLine($"Orpheus backup made {DateTime.Now:yyyy-MM-dd HH:mm}.");
            w.WriteLine("orpheus/config.json: Orpheus's settings. Restore it from Settings → Data and backups → Restore from backup (choose this zip).");
            w.WriteLine("notes/: your notes folder (Markdown files). Copy them back into the notes folder to restore.");
            if (partOfVault) w.WriteLine("Attachments elsewhere in your Obsidian vault (pictures, PDFs and so on) aren't in this backup.");
            w.WriteLine("modules/<module>/<folder>: each module's data folder. To restore one, stop the module and copy the folder back into its project.");
            if (skipped.Count > 0) w.WriteLine("Left out (too large or in use): " + string.Join(", ", skipped.Take(50)));
        }
        File.Move(tmp, path, true);

        foreach (var old in new DirectoryInfo(folder).GetFiles("*-auto-*.zip").Where(f => f.Name.StartsWith(Prefix) || f.Name.StartsWith(OldPrefix))
                     .OrderByDescending(f => f.Name[(f.Name.IndexOf("-auto-", StringComparison.Ordinal) + 6)..]).Skip(keep))
        {
            try { old.Delete(); } catch { }
        }
        return path;
    }

    static void AddFolder(ZipArchive zip, string dir, string prefix, List<string> skipped, Func<string, bool>? skip = null,
        Func<string, bool>? include = null)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (skip?.Invoke(Path.GetDirectoryName(file)!) == true || file.EndsWith(".partial") || file.EndsWith(".tmp")) continue;
            var rel = Path.GetRelativePath(dir, file).Replace('\\', '/');
            if (include?.Invoke(rel) == false) continue;
            try
            {
                var info = new FileInfo(file);
                if (info.Length > MaxFileBytes) { skipped.Add($"{prefix}/{rel}"); continue; }
                // Files a running module has open (its database) can still be read.
                using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var entry = zip.CreateEntry($"{prefix}/{rel}", CompressionLevel.Optimal);
                entry.LastWriteTime = info.LastWriteTime;
                using var dst = entry.Open();
                src.CopyTo(dst);
            }
            catch (IOException) { skipped.Add($"{prefix}/{rel}"); }
            catch (UnauthorizedAccessException) { skipped.Add($"{prefix}/{rel}"); }
        }
    }

    /// <summary>Reads orpheus/config.json (or an older myhub/config.json) out of a backup zip (for Restore).</summary>
    public static string ReadConfigFromZip(string zipPath)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var e = zip.GetEntry("orpheus/config.json") ?? zip.GetEntry("myhub/config.json") // made before the rename from MyHub
            ?? throw new InvalidDataException("This zip isn't an Orpheus backup (it has no orpheus/config.json).");
        if (e.Length > ConfigService.MaxConfigBytes) throw new InvalidDataException("The settings in this backup are too large.");
        using var r = new StreamReader(e.Open());
        return r.ReadToEnd();
    }
}
