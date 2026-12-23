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
        cfg.Apps ??= new();
        cfg.Widgets ??= new();
        cfg.CustomThemes ??= new();
        if (cfg.Version < 2) UpgradeTheme(cfg);
        cfg.Version = HubConfig.CurrentVersion;
        cfg.Modules ??= new();
        cfg.Claude ??= new();
        cfg.Notifications ??= new();
        cfg.Notifications.QuietModules ??= new();
        cfg.Backup ??= new();
        cfg.Backup.Keep = Math.Clamp(cfg.Backup.Keep, 1, 100);
        cfg.Dash ??= new();
        cfg.Dash.Order ??= new();
        cfg.Dash.Hidden ??= new();
        cfg.Dash.Weather ??= new();
        cfg.Dash.Stores ??= new();
        DashPanels.Clean(cfg.Dash);
        cfg.Voice ??= new();
        cfg.Sessions ??= new();
        cfg.Sessions.LastClaude ??= "";
        if (!Voice.VoiceModels.Voices.Any(v => v.Name == cfg.Voice.Voice)) cfg.Voice.Voice = Voice.VoiceModels.Voices[0].Name;
        cfg.Voice.Speed = double.IsFinite(cfg.Voice.Speed) ? Math.Clamp(cfg.Voice.Speed, 0.8, 1.4) : 1;
        if (!DashData.Markets.Any(m => m.Symbol == cfg.Dash.Market)) cfg.Dash.Market = DashData.Markets[0].Symbol;
        if (!DashData.IsPeriod(cfg.Dash.MarketPeriod ?? "")) cfg.Dash.MarketPeriod = "1M";
        if (!DashData.IsPeriod(cfg.Dash.FxPeriod ?? "")) cfg.Dash.FxPeriod = "3M";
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

    /// <summary>
    /// Once per settings file: move to the two-accent look. A theme picked from the list gets that theme's new colours
    /// (editing a colour renames a theme "Custom", so these are untouched copies). Your own look is kept in the saved
    /// themes, one click away, and the new default goes on. The background image and effect stay either way.
    /// </summary>
    static void UpgradeTheme(HubConfig cfg)
    {
        var t = cfg.Theme;
        if (ThemePresets.Find(t.Name) is { } preset) t.CopyColorsFrom(preset);
        else
        {
            var old = t.Clone();
            if (old.Name is "Custom" or "") old.Name = "Previous look";
            old.HeadingFont = old.NumberFont = null; // it had one font
            if (cfg.CustomThemes.All(c => !string.Equals(c.Name, old.Name, StringComparison.OrdinalIgnoreCase))) cfg.CustomThemes.Add(old);
            t.CopyColorsFrom(ThemePresets.All[0]);
        }
        foreach (var c in cfg.CustomThemes.Where(c => c.HeadingFont == ThemePresets.DefaultHeadingFont && c.FontFamily != ThemePresets.DefaultFont))
            c.HeadingFont = c.NumberFont = null;
        t.FontFamily = ThemePresets.DefaultFont;
        t.HeadingFont = ThemePresets.DefaultHeadingFont;
        t.NumberFont = ThemePresets.DefaultNumberFont;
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
