namespace Orpheus.Models;

/// <summary>
/// The user's theme: a colour scheme plus font, corner radius and background options.
/// Colours are hex strings so config.json stays readable. Every role after Accent is optional: themes saved before
/// it existed (or made by hand) leave it empty and ThemeService works it out from the others.
/// </summary>
public class ThemeSettings
{
    public string Name { get; set; } = "Ember";
    public string Background { get; set; } = "#0A0706";
    public string Surface { get; set; } = "#130E0C";
    public string SurfaceAlt { get; set; } = "#1C1512";
    public string Line { get; set; } = "#2D231E";
    public string Text { get; set; } = "#F6F1EE";
    public string SubText { get; set; } = "#ACA5A1";
    public string Accent { get; set; } = "#FF8A3D";

    /// <summary>The second accent: buttons, selections and the dashboard's core blend from Accent to this. Empty = worked out from Accent.</summary>
    public string? Accent2 { get; set; }
    /// <summary>The focal colour, for the one thing to look at first. Empty = straight across from the accents. Always shown between 120 and 240 degrees round the colour wheel from Accent (ChartColors.Focal).</summary>
    public string? Accent3 { get; set; }
    /// <summary>Graph colours, in order. Empty = worked out from the two accents so they can be told apart (ChartColors).</summary>
    public string? Chart1 { get; set; }
    public string? Chart2 { get; set; }
    public string? Chart3 { get; set; }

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
    /// <summary>Text and controls.</summary>
    public string FontFamily { get; set; } = ThemePresets.DefaultFont;
    /// <summary>Titles and headers. Empty = the text font.</summary>
    public string? HeadingFont { get; set; } = ThemePresets.DefaultHeadingFont;
    /// <summary>Numbers, times and code. Empty = Cascadia Mono.</summary>
    public string? NumberFont { get; set; } = ThemePresets.DefaultNumberFont;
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
        Accent2 = o.Accent2;
        Accent3 = o.Accent3;
        Chart1 = o.Chart1;
        Chart2 = o.Chart2;
        Chart3 = o.Chart3;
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
    /// <summary>Text, titles and numbers for new installs. All three come with Orpheus (Assets/fonts).</summary>
    public const string DefaultFont = "Geist", DefaultHeadingFont = "Oxanium", DefaultNumberFont = "JetBrains Mono";

    /// <summary>
    /// What every font choice falls back to: Windows 11's own UI font, then Segoe UI. WPF only knows the variable font by
    /// its optical-size families, so "Text" comes first (it's the one meant for UI sizes).
    /// </summary>
    public const string WindowsFont = "Segoe UI Variable Text, Segoe UI Variable, Segoe UI";

    /// <summary>The fallback for numbers and code: every digit the same width, so columns and clocks don't jitter.</summary>
    public const string MonoFont = "Cascadia Mono, Cascadia Code, Consolas";

    /// <summary>
    /// A dark scheme: near-black ground, panel one step up, two accents. LineStrong, the status colours' contrast and the
    /// accents are checked by scripts/theme-contrast.py; graph colours come from the accents unless a scheme sets them.
    /// </summary>
    static ThemeSettings Dark(string name, string bg, string panel, string hover, string track, string line, string lineStrong,
                              string accent, string accent2, bool warm = false, string? charts = null) => new()
    {
        Name = name, Background = bg, Surface = panel, SurfaceAlt = hover, Hover = hover, Track = track, Line = line,
        LineStrong = lineStrong, Accent = accent, Accent2 = accent2, OnAccent = "#0B0705",
        Chart1 = charts?.Split(' ')[0], Chart2 = charts?.Split(' ')[1], Chart3 = charts?.Split(' ')[2],
        Text = warm ? "#F6F1EE" : "#F2F4F7", Text2 = warm ? "#D2CBC6" : "#C9CFD8",
        SubText = warm ? "#ACA5A1" : "#A3ABB8", Faint = warm ? "#968F8B" : "#8A93A1",
        Warning = "#FFB547", Success = "#3DDC97", Danger = "#FF7A7A", CornerRadius = 14,
    };

    static ThemeSettings Light(string name, string bg, string panel, string hover, string track, string line, string lineStrong,
                               string accent, string accent2) => new()
    {
        Name = name, Background = bg, Surface = panel, SurfaceAlt = hover, Hover = hover, Track = track, Line = line,
        LineStrong = lineStrong, Accent = accent, Accent2 = accent2, OnAccent = "#FFFFFF",
        Text = "#0B0D10", Text2 = "#2B3038", SubText = "#4A515C", Faint = "#5B6370",
        Warning = "#A35500", Success = "#0C7F4E", Danger = "#C8283C", CornerRadius = 14,
    };

    /// <summary>Ember first: it's the default for new installs.</summary>
    public static readonly IReadOnlyList<ThemeSettings> All = new[]
    {
        Dark("Ember",    "#0A0706", "#130E0C", "#1C1512", "#241B17", "#2D231E", "#6B5E57", "#FF8A3D", "#FF5C93", warm: true, "#F07020 #E8457E #2E9BE6"),
        Dark("Graphite", "#050505", "#0E0F11", "#16181B", "#1C1F23", "#23262B", "#5F646C", "#4CC2FF", "#FF6FA3", charts: "#2E9BE6 #E8457E #72AA17"),
        Dark("Ice",      "#05070A", "#0C1016", "#131922", "#18202A", "#1F2833", "#5A6675", "#67E8F9", "#9D8CFF"),
        Dark("Acid",     "#050705", "#0C0F0C", "#131813", "#182018", "#212A21", "#5B685B", "#C6FF3D", "#D27BFF"),
        Dark("Violet",   "#08070C", "#0E0D15", "#15131F", "#1B1928", "#272437", "#64607A", "#A78BFA", "#4CD6E8"),
        Dark("Rose",     "#0A0708", "#120D0F", "#1A1316", "#22181C", "#31232A", "#6E6067", "#FF5C7A", "#FFA25C", warm: true),
        Dark("Midnight", "#0A0C12", "#121620", "#1A1F2C", "#20273A", "#293046", "#5F6884", "#7C8CFF", "#5CE0C8"),
        Dark("Ocean",    "#060C16", "#0D1726", "#142134", "#1A2A42", "#21334F", "#566D8C", "#38BDF8", "#4FE3B0"),
        Dark("Forest",   "#070D0A", "#0E1713", "#15211B", "#1B2A23", "#24362D", "#58705F", "#4FD18B", "#F2C14E"),
        Dark("Sunset",   "#100A0D", "#1A1115", "#24181E", "#2D1E26", "#3A2731", "#77606B", "#FF8A5C", "#C98BFF", warm: true),
        Dark("Grape",    "#0B0812", "#140F1E", "#1D162A", "#251D36", "#312646", "#6B5E85", "#B57CFF", "#FF7AB8"),
        Light("Paper",    "#F5F6F8", "#FFFFFF", "#E9ECF1", "#E2E6EC", "#D5DAE1", "#858C96", "#0062E6", "#C2337E"),
        Light("Daylight", "#F6F3EE", "#FFFFFF", "#EEE9E1", "#E7E1D7", "#DCD5CA", "#8E877B", "#2F55E0", "#B8470B"),
    };

    public static ThemeSettings? Find(string name) => All.FirstOrDefault(p => p.Name == name);
}
