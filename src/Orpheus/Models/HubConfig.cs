using System.Text.Json.Serialization;

namespace Orpheus.Models;

public class HubConfig
{
    /// <summary>The layout of this file. 2 = the two-accent themes and separate fonts (see ConfigService.Parse).</summary>
    public const int CurrentVersion = 2;
    public int Version { get; set; } = 1;
    public string DisplayName { get; set; } = "";
    public ThemeSettings Theme { get; set; } = ThemePresets.All[0].Clone();
    public List<ThemeSettings> CustomThemes { get; set; } = new();
    public List<AppEntry> Apps { get; set; } = new();
    /// <summary>What the old Widgets page held. The dashboard still keeps to-dos, the quick note, lights, speed tests and the like in the first of each type here.</summary>
    public List<WidgetConfig> Widgets { get; set; } = new();
    public List<ModuleEntry> Modules { get; set; } = new();
    public ClaudeSettings Claude { get; set; } = new();
    public NotificationSettings Notifications { get; set; } = new();
    public BackupSettings Backup { get; set; } = new();
    public NotesSettings Notes { get; set; } = new();
    public LocalAiSettings LocalAi { get; set; } = new();
    public SessionSettings Sessions { get; set; } = new();
    public DashSettings Dash { get; set; } = new();
    public VoiceSettings Voice { get; set; } = new();
    /// <summary>Stop a running module after this many minutes without use (0 = never). Modules set to start with Orpheus are kept running.</summary>
    public int ModuleIdleStopMinutes { get; set; }
    /// <summary>Order the sidebar's modules by how often they're opened (recent use counts more) instead of the list order.</summary>
    public bool ModulesByUse { get; set; }
    /// <summary>The sidebar shows only its icons.</summary>
    public bool SidebarIcons { get; set; }

    /// <summary>The Apps page and its search. Off, the apps you've added are kept, and Quick launch and Recent still work.</summary>
    public bool ShowAppsPage { get; set; }
    /// <summary>Once a day, look on GitHub for new versions of Orpheus and its projects (nothing is changed or installed).</summary>
    public bool CheckForUpdates { get; set; } = true;
    public bool MinimizeOnLaunch { get; set; }
    public bool HotkeyEnabled { get; set; } = true;
    public string StartPage { get; set; } = "Dashboard";
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public bool WindowMaximized { get; set; }
}

public class AppEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    /// <summary>Program, shortcut, file, folder, URL or shell:AppsFolder\... id.</summary>
    public string Path { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string WorkingDirectory { get; set; } = "";
    public string Category { get; set; } = "General";
    public string? IconPath { get; set; }
    public bool RunAsAdmin { get; set; }
    public bool Favourite { get; set; }
    public int LaunchCount { get; set; }
    public DateTime? LastLaunched { get; set; }

    [JsonIgnore]
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[..1].ToUpperInvariant();

    public AppEntry Clone() => (AppEntry)MemberwiseClone();
}

/// <summary>A hub module the user added: a project folder containing a manifest.json (hub contract v1).</summary>
public class ModuleEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Folder { get; set; } = "";
    /// <summary>Port reused between launches so the module's page keeps its saved settings (localStorage is per origin).</summary>
    public int? Port { get; set; }
    /// <summary>SHA-256 of the manifest the user approved. If the manifest changes, Orpheus asks again before running it.</summary>
    public string ApprovedHash { get; set; } = "";
    public bool AutoStart { get; set; }
    /// <summary>When its page was opened (UTC, the latest 60), for ordering the sidebar by use.</summary>
    public List<DateTime> Opens { get; set; } = new();
}

public class WidgetConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Type { get; set; } = "";
    public string Size { get; set; } = "Small";
    public Dictionary<string, string> Settings { get; set; } = new();
}


/// <summary>The built-in Claude Code chat (runs your own Claude Code login; no API key).</summary>
public class ClaudeSettings
{
    /// <summary>claude.exe to run; empty = find it automatically.</summary>
    public string ExePath { get; set; } = "";
    /// <summary>Folder the chat starts in (Claude reads its CLAUDE.md); empty = C:\Code.</summary>
    public string WorkingFolder { get; set; } = "";
    /// <summary>Continue the previous conversation when the chat starts.</summary>
    public bool ContinueLast { get; set; } = true;
    /// <summary>Model for the chat (a Claude model id); empty = Claude Code's own default.</summary>
    public string Model { get; set; } = "";
    /// <summary>
    /// Model given to each module (by module id). The chat switches to it when you pick that module, and the
    /// module's backend gets it as HUB_CLAUDE_MODEL for its own AI features. Missing = the chat model in the
    /// chat, and the module's own setting in the module.
    /// </summary>
    public Dictionary<string, string> ModuleModels { get; set; } = new();
    /// <summary>Your own one-click prompts on the Claude page; null = the starter set.</summary>
    public List<SavedPrompt>? SavedPrompts { get; set; }
}

/// <summary>The Sessions tab beside the Claude and Local AI chats.</summary>
public class SessionSettings
{
    public bool ClaudeOpen { get; set; } = true;
    public bool LocalOpen { get; set; } = true;
    /// <summary>Also list Night Shift's jobs and other programs' runs.</summary>
    public bool ShowBackground { get; set; }
    /// <summary>The Claude session last open on the Claude page, to carry on with next time.</summary>
    public string LastClaude { get; set; } = "";
}

public class SavedPrompt
{
    public string Name { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Module to work on when it's sent (the chat switches to that module's model); empty = the whole hub.</summary>
    public string Module { get; set; } = "";
}

public class NotificationSettings
{
    /// <summary>Also pop up Windows notifications (the feed in Orpheus always collects them).</summary>
    public bool WindowsPopups { get; set; } = true;
    /// <summary>Modules whose alerts go to the feed only, without a pop-up (e.g. ones that already show their own).</summary>
    public List<string> QuietModules { get; set; } = new() { "dealer" }; // Dealer shows its own Windows notifications
}

public class BackupSettings
{
    /// <summary>off, 6h, daily, 3d or weekly.</summary>
    public string Frequency { get; set; } = "daily";
    /// <summary>How many automatic backups to keep (older ones are deleted).</summary>
    public int Keep { get; set; } = 7;
    /// <summary>Where backups go; empty = the "backups" folder next to the settings.</summary>
    public string Folder { get; set; } = "";
    /// <summary>Where all but the newest backup go, so a synced folder holds only one; empty = they stay in <see cref="Folder"/>.</summary>
    public string OlderFolder { get; set; } = "";
    /// <summary>Also copy each module's data folder (.&lt;id&gt;_data in its project), skipping very large files.</summary>
    public bool IncludeModuleData { get; set; } = true;
    public DateTime? LastBackup { get; set; }
    public string? LastError { get; set; }
}

/// <summary>The dashboard and Today page: which panels, in what order, and what they show.</summary>
public class DashSettings
{
    /// <summary>Panel ids in order; ones missing here go at the end, so new panels appear by themselves.</summary>
    public List<string> Order { get; set; } = new();
    public List<string> Hidden { get; set; } = new();
    /// <summary>The same two for an ultrawide, once one has been used; until then it shows what the laptop does.</summary>
    public List<string>? WideOrder { get; set; }
    public List<string>? WideHidden { get; set; }
    /// <summary>
    /// Where panels are, for each screen size ("m" a laptop, "x" an ultrawide, "s" a small window): panel id to column, row,
    /// width and height in grid steps. The page works them out (layout.js). Column -1 asks it to place the panel by its order
    /// again; a width or height of 0 asks for the panel's usual one.
    /// </summary>
    public Dictionary<string, Dictionary<string, int[]>> Spots { get; set; } = new();
    /// <summary>
    /// How the Swarm is shown on a laptop ("m") and an ultrawide ("x"): "style:side" (Assets/dash/heroes.js), or "style:own" once
    /// it's been dragged. Missing = the usual one. Placed is the last one each screen size was arranged for; the page catches up.
    /// </summary>
    public Dictionary<string, string> Hero { get; set; } = new();
    public Dictionary<string, string> Placed { get; set; } = new();
    /// <summary>Goes up whenever a panel is moved, so undoing an old change never undoes your arranging since.</summary>
    public int Moves { get; set; }
    /// <summary>A Yahoo Finance symbol from DashData.Markets, and the periods last picked.</summary>
    public string Market { get; set; } = "^GSPC";
    public string MarketPeriod { get; set; } = "1M";
    public string FxPeriod { get; set; } = "3M";
    /// <summary>Location set on the dashboard (lat, lon, place); empty = the one in Widgets, from before.</summary>
    public Dictionary<string, string> Weather { get; set; } = new();
    /// <summary>Options picked from a panel's right-click menu, and panels added beside the built-in ones (see DashPanels).</summary>
    public List<WidgetConfig> Panels { get; set; } = new();
    /// <summary>To-dos and speed tests made on the dashboard when Widgets has none to share.</summary>
    public List<WidgetConfig> Stores { get; set; } = new();
    /// <summary>Layouts you've saved under a name.</summary>
    public List<SavedLayout> Layouts { get; set; } = new();
}

/// <summary>A dashboard layout saved under a name, for one size of screen: the same parts as in DashSettings, and the panels you'd added.</summary>
public class SavedLayout
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public List<string> Order { get; set; } = new();
    public List<string> Hidden { get; set; } = new();
    public Dictionary<string, Dictionary<string, int[]>> Spots { get; set; } = new();
    public Dictionary<string, string> Hero { get; set; } = new();
    public Dictionary<string, string> Placed { get; set; } = new();
    public List<WidgetConfig> Panels { get; set; } = new();
    /// <summary>The size of screen it was saved on: "x" makes it an ultrawide layout, anything else a laptop one.</summary>
    public string Screen { get; set; } = "";
}

/// <summary>Talking to Orpheus and having it talk back (see Voice/).</summary>
public class VoiceSettings
{
    /// <summary>A name from VoiceModels.Voices.</summary>
    public string Voice { get; set; } = "Maeve";
    /// <summary>1 = normal; 0.8 to 1.4.</summary>
    public double Speed { get; set; } = 1;
    /// <summary>Send a spoken question once you stop talking.</summary>
    public bool AutoSend { get; set; } = true;
    /// <summary>Answer on the dashboard (false = open the question on the Claude page instead).</summary>
    public bool AnswerHere { get; set; } = true;
    /// <summary>Read answers out.</summary>
    public bool SpeakAnswers { get; set; } = true;
    /// <summary>Names and words you use, for training; null until you edit them (then they're suggested from your modules and projects).</summary>
    public List<string>? Words { get; set; }
    /// <summary>What dictation mishears, and what to write instead (from voice training).</summary>
    public List<VoiceFix> Fixes { get; set; } = new();
    /// <summary>How each training session went, oldest first.</summary>
    public List<VoiceScore> Trained { get; set; } = new();
}

/// <summary>Words dictation gets wrong for you. Heard is in small letters.</summary>
public class VoiceFix
{
    public string Heard { get; set; } = "";
    public string Write { get; set; } = "";
    /// <summary>"always", or "fits": left as heard, and Claude is told it may be the other word.</summary>
    public string Use { get; set; } = "always";
}

/// <summary>The share of words dictation got right, 0 to 1: on its own, and with the fixes you had by then.</summary>
public class VoiceScore
{
    public DateTime At { get; set; }
    public int Lines { get; set; }
    public double Heard { get; set; }
    public double Mended { get; set; }
}

/// <summary>The Local AI page: chat with models in Ollama on this PC.</summary>
public class LocalAiSettings
{
    /// <summary>Where Ollama listens.</summary>
    public string Address { get; set; } = "http://127.0.0.1:11434";
    /// <summary>The model last chosen on the page (remembered between runs).</summary>
    public string LastModel { get; set; } = "";
    /// <summary>The model picked when you switch to each group; empty = the first installed one.</summary>
    public string DefaultEfficient { get; set; } = "qwen3.5:4b";
    public string DefaultUncensored { get; set; } = "huihui_ai/qwen3.5-abliterated:9b";
    /// <summary>Context size sent with every request (num_ctx). Bigger remembers more of the chat but uses more RAM.</summary>
    public int ContextSize { get; set; } = 8192;
    /// <summary>How long a model stays in memory after its last reply (Ollama keep_alive, e.g. "5m"; "0" = unload at once).</summary>
    public string KeepAlive { get; set; } = "5m";
    /// <summary>Let models that can think do so before replying (slower on a CPU).</summary>
    public bool Think { get; set; }
    /// <summary>Start Ollama when Orpheus starts, if it isn't running.</summary>
    public bool StartOllama { get; set; }
    /// <summary>Open the last conversation when the page opens.</summary>
    public bool ContinueLast { get; set; } = true;
}

public class NotesSettings
{
    /// <summary>Where notes are kept (one Markdown file each); empty = Notes in your user folder.</summary>
    public string Folder { get; set; } = "";
    /// <summary>The notes folder is shared with Obsidian ("Open in Obsidian" is shown).</summary>
    public bool Obsidian { get; set; }
    /// <summary>With Obsidian sharing on and Obsidian installed, the Notes page shows Obsidian itself.</summary>
    public bool ObsidianPage { get; set; } = true;
    /// <summary>In an existing vault, the folder that module and Claude notes go into (empty = the top).</summary>
    public string Subfolder { get; set; } = "";
    /// <summary>From the old one-way copy: a vault still to be moved to. Empty once that's done.</summary>
    public string ObsidianVault { get; set; } = "";
    /// <summary>The folder name last chosen for inside a vault.</summary>
    public string ObsidianSubfolder { get; set; } = "Orpheus";
}
