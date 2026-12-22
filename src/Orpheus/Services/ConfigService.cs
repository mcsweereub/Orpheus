using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Orpheus.Models;

namespace Orpheus.Services;

public static class ConfigService
{
#if DEBUG
    // Debug builds can point at a scratch folder for testing (--data <folder>, or ORPHEUS_DATA). Release builds always use %APPDATA%.
    static readonly string? Scratch = ScratchFolder();

    static string? ScratchFolder()
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "--data");
        // A --data with nothing after it stops here, rather than quietly using the real settings.
        if (i >= 0) return i + 1 < args.Length ? Path.GetFullPath(args[i + 1]) : throw new ArgumentException("--data needs a folder.");
        return Environment.GetEnvironmentVariable("ORPHEUS_DATA") is { Length: > 0 } custom ? custom : null;
    }

    /// <summary>Whether this run uses a scratch folder instead of your real settings.</summary>
    public static bool IsScratch => Scratch != null;

    public static string DataDir { get; } = Scratch ?? AppFolder(Environment.SpecialFolder.ApplicationData);
#else
    public static string DataDir { get; } = AppFolder(Environment.SpecialFolder.ApplicationData);
#endif

    public static string FilePath => Path.Combine(DataDir, "config.json");

    /// <summary>Machine-local data (module logs, embedded browser profile): %LOCALAPPDATA%\Orpheus.</summary>
    public static string LocalDataDir { get; } =
#if DEBUG
        Scratch != null ? Path.Combine(Scratch, "local") :
#endif
        AppFolder(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>
    /// The app's folder under %APPDATA% or %LOCALAPPDATA%. This app used to be called MyHub: the first time Orpheus
    /// starts, it renames the old MyHub folder so your settings, notes inbox and browser profile carry over. If the old
    /// folder can't be moved yet (a file still in use), it keeps using it and tries again next start.
    /// </summary>
    static string AppFolder(Environment.SpecialFolder root)
    {
        var parent = Environment.GetFolderPath(root);
        var current = Path.Combine(parent, "Orpheus");
        var old = Path.Combine(parent, "MyHub");
        if (Directory.Exists(current) || !Directory.Exists(old)) return current;
        try { Directory.Move(old, current); return current; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return old; }
    }

    public static HubConfig Current { get; private set; } = new();

    /// <summary>Raised whenever the app list (or launch stats) change.</summary>
    public static event Action? AppsChanged;

    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    static DispatcherTimer? _saveTimer;

    public static bool IsLoaded { get; private set; }

    /// <summary>Real configs are a few KB; anything bigger than this is refused rather than parsed.</summary>
    public const long MaxConfigBytes = 10 * 1024 * 1024;

    public static void Load()
    {
        IsLoaded = true;
        try
        {
            if (File.Exists(FilePath))
            {
                if (new FileInfo(FilePath).Length > MaxConfigBytes) throw new InvalidDataException("Config too large");
                Current = Parse(File.ReadAllText(FilePath)) ?? Defaults.Create();
                return;
            }
        }
        catch
        {
            try { File.Copy(FilePath, Path.Combine(DataDir, "config.broken.json"), true); } catch { }
        }
        Current = Defaults.Create();
        Save();
    }

    public static HubConfig? Parse(string json)
    {
        var cfg = JsonSerializer.Deserialize<HubConfig>(json, Options);
        if (cfg == null) return null;
        cfg.Theme ??= ThemePresets.All[0].Clone();
        // The old Graphite preset (#161616 ground) became the Instrument Graphite. Only an unedited copy is
        // upgraded; the font, radius and background the user picked stay as they were.
        if (cfg.Theme.Name == "Graphite" && cfg.Theme.SameColorsAs(ThemePresets.OldGraphite))
            cfg.Theme.CopyColorsFrom(ThemePresets.All[0]);
        cfg.Apps ??= new();
        cfg.Widgets ??= new();
        cfg.CustomThemes ??= new();
        cfg.Modules ??= new();
        cfg.Claude ??= new();
        cfg.Notifications ??= new();
        cfg.Notifications.QuietModules ??= new();
        cfg.Backup ??= new();
        cfg.Backup.Keep = Math.Clamp(cfg.Backup.Keep, 1, 100);
        cfg.Notes ??= new();
        cfg.Notes.Folder ??= "";
        cfg.Notes.ObsidianVault ??= "";
        if (string.IsNullOrWhiteSpace(cfg.Notes.ObsidianSubfolder)) cfg.Notes.ObsidianSubfolder = "Orpheus";
        // Renamed from MyHub: move the defaults it saved over to the new name.
        if (cfg.Notes.ObsidianSubfolder == "MyHub" && string.IsNullOrWhiteSpace(cfg.Notes.ObsidianVault)) cfg.Notes.ObsidianSubfolder = "Orpheus";
        foreach (var p in cfg.Claude.SavedPrompts ?? [])
        {
            p.Name = p.Name?.Replace("MyHub", "Orpheus") ?? "";
            p.Text = p.Text?.Replace("the myhub tools", "the orpheus tools").Replace("MyHub", "Orpheus") ?? "";
        }
        cfg.ModuleIdleStopMinutes = Math.Clamp(cfg.ModuleIdleStopMinutes, 0, 24 * 60);
        cfg.DashboardColumns = Math.Clamp(cfg.DashboardColumns, 2, 10);
        cfg.DashboardSideSpace = double.IsFinite(cfg.DashboardSideSpace) ? Math.Clamp(cfg.DashboardSideSpace, 0, 0.3) : 0;
        cfg.DashboardMaxScale = double.IsFinite(cfg.DashboardMaxScale) ? Math.Clamp(cfg.DashboardMaxScale, 0.8, 2.2) : 1.25;
        foreach (var w in cfg.Widgets) w.Settings ??= new();
        return cfg;
    }

    public static void Save()
    {
        _saveTimer?.Stop();
        try
        {
            Directory.CreateDirectory(DataDir);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, Options));
            File.Move(tmp, FilePath, true);
        }
        catch { /* never crash the UI because of a save */ }
    }

    /// <summary>Debounced save for rapid changes (typing, sliders).</summary>
    public static void SaveSoon()
    {
        if (_saveTimer == null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _saveTimer.Tick += (_, _) => Save();
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public static void NotifyAppsChanged()
    {
        Save();
        AppsChanged?.Invoke();
    }

    public static void Replace(HubConfig cfg)
    {
        Current = cfg;
        Save();
    }
}
