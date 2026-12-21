namespace Orpheus.Models;

/// <summary>
/// The user's theme: a colour scheme plus font, corner radius and background options.
/// Colours are hex strings so config.json stays readable. The roles added for the Instrument look
/// (Hover, Track, LineStrong, OnAccent, Text2, Faint, Warning, Success, Danger) are optional: themes
/// saved before they existed leave them empty and ThemeService works them out from the others.
/// </summary>
public class ThemeSettings
{
    public string Name { get; set; } = "Graphite";
    public string Background { get; set; } = "#000000";
    public string Surface { get; set; } = "#0A0A0A";
    public string SurfaceAlt { get; set; } = "#141414";
    public string Line { get; set; } = "#2A2A2A";
    public string Text { get; set; } = "#F2F4F7";
    public string SubText { get; set; } = "#A3ABB8";
    public string Accent { get; set; } = "#FFFFFF";

    /// <summary>Hovered rows and nav items. Empty = text colour at 7%.</summary>
    public string? Hover { get; set; }
    /// <summary>Progress/usage bar tracks and quiet dividers (sidebar edge). Empty = between surface and line.</summary>
    public string? Track { get; set; }
    /// <summary>Borders that identify a control (inputs, outlined buttons): at least 3:1. Empty = worked out from Line.</summary>
    public string? LineStrong { get; set; }
    /// <summary>Text on accent fills. Empty = black or white, whichever the accent needs.</summary>
    public string? OnAccent { get; set; }
    /// <summary>Text one step quieter than Text (chips, secondary values). Empty = between Text and SubText.</summary>
    public string? Text2 { get; set; }
    /// <summary>The quietest readable text: uppercase labels, captions (still at least 4.5:1). Empty = SubText.</summary>
    public string? Faint { get; set; }
    public string? Warning { get; set; }
    /// <summary>Good news and "up" numbers.</summary>
    public string? Success { get; set; }
    /// <summary>Errors and "down" numbers.</summary>
    public string? Danger { get; set; }

    public double CornerRadius { get; set; } = 12;
    /// <summary>Kept so older settings files load. Panels are always drawn opaque now, so nothing shows through them.</summary>
    public double SurfaceOpacity { get; set; } = 1.0;
    public string FontFamily { get; set; } = ThemePresets.DefaultFont;
    public string? BackgroundImage { get; set; }
    public double BackgroundImageOpacity { get; set; } = 0.35;
    /// <summary>Animated generated background: "none" or a key from BackgroundEffects.All (helix, aurora…).</summary>
    public string BackgroundEffect { get; set; } = "none";
    public double BackgroundEffectStrength { get; set; } = 0.6;

    public ThemeSettings Clone() => (ThemeSettings)MemberwiseClone();

    /// <summary>Copies the palette only, keeping font, radius and background image.</summary>
    public void CopyColorsFrom(ThemeSettings o)
    {
        Name = o.Name;
        Background = o.Background;
        Surface = o.Surface;
        SurfaceAlt = o.SurfaceAlt;
        Line = o.Line;
        Text = o.Text;
        SubText = o.SubText;
        Accent = o.Accent;
        Hover = o.Hover;
        Track = o.Track;
        LineStrong = o.LineStrong;
        OnAccent = o.OnAccent;
        Text2 = o.Text2;
        Faint = o.Faint;
        Warning = o.Warning;
        Success = o.Success;
        Danger = o.Danger;
    }

    /// <summary>True when the colours are exactly the ones a preset sets (so it's safe to upgrade it to a newer version).</summary>
    public bool SameColorsAs(ThemeSettings o) =>
        Eq(Background, o.Background) && Eq(Surface, o.Surface) && Eq(SurfaceAlt, o.SurfaceAlt) && Eq(Line, o.Line) &&
        Eq(Text, o.Text) && Eq(SubText, o.SubText) && Eq(Accent, o.Accent);

    static bool Eq(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
}

public static class ThemePresets
{
    /// <summary>
    /// Windows 11's own UI font, then Segoe UI where it's missing. WPF only knows the variable font by its
    /// optical-size families, so "Text" comes first (it's the one meant for UI sizes).
    /// </summary>
    public const string DefaultFont = "Segoe UI Variable Text, Segoe UI Variable, Segoe UI";

    /// <summary>Numbers, times and code: every digit the same width, so columns and clocks don't jitter.</summary>
    public const string MonoFont = "Cascadia Mono, Cascadia Code, Consolas";

    // Shared by every dark scheme (docs/mockups/dashboard-instrument.dc.html).
    const string DText = "#F2F4F7", DText2 = "#C9CFD8", DSub = "#A3ABB8", DFaint = "#8A93A1";
    const string DWarn = "#FFB547", DUp = "#3DDC97", DDown = "#FF7A7A";

    /// <summary>An Instrument scheme. Line-strong shades are the mockup's, lightened until they pass 3:1 (scripts/theme-contrast.py).</summary>
    static ThemeSettings Dark(string name, string bg, string panel, string hover, string track, string line, string lineStrong,
                              string accent, string onAccent) => new()
    {
        Name = name, Background = bg, Surface = panel, SurfaceAlt = hover, Hover = hover, Track = track, Line = line,
        LineStrong = lineStrong, Accent = accent, OnAccent = onAccent,
        Text = DText, Text2 = DText2, SubText = DSub, Faint = DFaint, Warning = DWarn, Success = DUp, Danger = DDown,
        CornerRadius = 12,
    };

    /// <summary>Presets from before the Instrument look: only the original roles; the rest are worked out.</summary>
    static ThemeSettings Classic(string name, string bg, string surface, string alt, string line,
                                 string text, string sub, string accent) => new()
    {
        Name = name, Background = bg, Surface = surface, SurfaceAlt = alt, Line = line, Text = text, SubText = sub, Accent = accent,
        Hover = null, Track = null, LineStrong = null, OnAccent = null, Text2 = null, Faint = null,
        Warning = null, Success = null, Danger = null, CornerRadius = 14,
    };

    /// <summary>Graphite first: it's the default for new installs.</summary>
    public static readonly IReadOnlyList<ThemeSettings> All = new[]
    {
        Dark("Graphite", "#000000", "#0A0A0A", "#141414", "#1C1C1C", "#2A2A2A", "#5E5E5E", "#FFFFFF", "#000000"),
        Dark("Ice",      "#07080A", "#0D0F13", "#14171C", "#1A1E24", "#262B33", "#5F646C", "#4CC2FF", "#04121A"),
        Dark("Ember",    "#0A0807", "#120E0C", "#1A1512", "#221B17", "#30261F", "#69605B", "#FF8A3D", "#1A0A00"),
        Dark("Acid",     "#060806", "#0B0E0B", "#121612", "#181D18", "#232A23", "#5E6660", "#C6FF3D", "#0B1200"),
        Dark("Violet",   "#08070C", "#0E0D15", "#15131F", "#1B1928", "#272437", "#626072", "#A78BFA", "#120A2A"),
        Dark("Rose",     "#0A0708", "#120D0F", "#1A1316", "#22181C", "#31232A", "#6A5E65", "#FF5C7A", "#1F0309"),
        new ThemeSettings
        {
            Name = "Paper", Background = "#F5F6F8", Surface = "#FFFFFF", SurfaceAlt = "#E9ECF1", Hover = "#E9ECF1",
            Track = "#E2E6EC", Line = "#D5DAE1", LineStrong = "#858C96", Accent = "#0062E6", OnAccent = "#FFFFFF",
            Text = "#0B0D10", Text2 = "#2B3038", SubText = "#4A515C", Faint = "#5B6370",
            // The mockup's warn #B45F00 and up #0E8A55 are 4.2:1 and 4.1:1 on this background; darkened to pass 4.5:1.
            Warning = "#A35500", Success = "#0C7F4E", Danger = "#C8283C", CornerRadius = 12,
        },
        // Classic schemes, kept for anyone who uses them. The old Graphite and the old (light) Rose were
        // replaced by the Instrument schemes of the same name; ConfigService upgrades a saved copy of the old Graphite.
        Classic("Midnight", "#0E1014", "#171A21", "#20242E", "#2A2F3B", "#E9EBF1", "#8A91A5", "#7C8CFF"),
        Classic("Daylight", "#F3F4F7", "#FFFFFF", "#ECEEF2", "#DDE0E7", "#1B1F29", "#646B7D", "#3D63F2"),
        Classic("Forest",   "#0D1411", "#141E19", "#1B2822", "#26362E", "#E3EFE8", "#86A193", "#4FD18B"),
        Classic("Sunset",   "#1A1014", "#24161C", "#2F1D25", "#3C2630", "#F6E9EC", "#B2909A", "#FF8A5C"),
        Classic("Ocean",    "#0A1220", "#101B2E", "#16243B", "#1F3150", "#E4EDFA", "#8399B8", "#38BDF8"),
        Classic("Grape",    "#120E1A", "#1A1525", "#231C31", "#2E2540", "#EEE8F8", "#9B8FB3", "#B57CFF"),
    };

    /// <summary>The pre-Instrument Graphite. A saved theme with exactly these colours is upgraded to the new Graphite.</summary>
    public static readonly ThemeSettings OldGraphite =
        Classic("Graphite", "#161616", "#1F1F1F", "#292929", "#333333", "#EDEDED", "#9A9A9A", "#E5E5E5");

    public static ThemeSettings? Find(string name) => All.FirstOrDefault(p => p.Name == name);
}
