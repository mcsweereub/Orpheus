using System.Globalization;
using System.Windows.Media;

namespace Orpheus.Helpers;

/// <summary>
/// The Orpheus design language (docs/design-language.md) as --hub-* CSS variables for module pages. These are
/// added on top of the theme colours EmbeddedWeb already passes; no existing name changes.
/// Two kinds: fixed scales (spacing, type, motion) that are the same for every theme, and values worked out from
/// the current theme (a border colour that always passes 3:1, status colours for dark or light, depth).
/// </summary>
public static class DesignTokens
{
    /// <summary>Bumped when tokens are added or their meaning changes. Pages see it as data-hub-design.</summary>
    public const int Version = 3;

    /// <summary>Spacing, type and motion: identical in every theme.</summary>
    public static readonly IReadOnlyDictionary<string, string> Fixed = new Dictionary<string, string>
    {
        // Spacing: a 4px scale. Small steps inside controls, large steps between sections.
        ["--hub-space-3xs"] = "2px",
        ["--hub-space-2xs"] = "4px",
        ["--hub-space-xs"] = "8px",
        ["--hub-space-sm"] = "12px",
        ["--hub-space-md"] = "16px",
        ["--hub-space-lg"] = "24px",
        ["--hub-space-xl"] = "32px",
        ["--hub-space-2xl"] = "48px",
        ["--hub-space-3xl"] = "64px",

        // Type: CSS `font` shorthands (weight size/line-height family), used as `font: var(--hub-type-ui)`.
        ["--hub-type-caption"] = "400 12px/18px var(--hub-font)",
        ["--hub-type-ui-dense"] = "400 13px/20px var(--hub-font)",
        ["--hub-type-ui"] = "400 14px/23px var(--hub-font)",
        ["--hub-type-reading"] = "400 16px/26px var(--hub-font)",
        ["--hub-type-subtitle"] = "600 20px/28px var(--hub-font-heading)",
        ["--hub-type-title"] = "600 24px/32px var(--hub-font-heading)",
        ["--hub-type-headline"] = "600 32px/40px var(--hub-font-heading)",
        ["--hub-type-display"] = "600 40px/48px var(--hub-font-heading)",
        // ch is the width of the digit 0, wider than a letter: 49ch holds about 57-69 characters (docs/design-language.md).
        ["--hub-measure"] = "49ch",
        // Uppercase section labels (12px) are tracked out by this much.
        ["--hub-label-tracking"] = "0.08em",

        // Motion: short, decelerating on the way in, quicker on the way out.
        ["--hub-duration-instant"] = "100ms",
        ["--hub-duration-fast"] = "150ms",
        ["--hub-duration-normal"] = "200ms",
        ["--hub-duration-slow"] = "300ms",
        ["--hub-ease-out"] = "cubic-bezier(0.05, 0.7, 0.1, 1)",
        ["--hub-ease-in"] = "cubic-bezier(0.3, 0, 1, 1)",
        ["--hub-ease-standard"] = "cubic-bezier(0.2, 0, 0, 1)",

        // Size of a standard control and the smallest thing anyone should have to click.
        ["--hub-control-height"] = "32px",
        ["--hub-target-min"] = "24px",
    };

    /// <summary>Values that depend on the current theme's colours and corner radius.</summary>
    public static Dictionary<string, string> ForTheme(Color bg, Color surface, Color line, Color text, Color accent,
                                                      double radius, bool light)
    {
        var lineStrong = LineStrong(line, text, bg, surface);
        return new Dictionary<string, string>
        {
            // Borders that identify a control (inputs, checkboxes) must reach 3:1; `--hub-line` is decorative only.
            ["--hub-line-strong"] = Hex(lineStrong),
            ["--hub-hover"] = Rgba(text, 0.07),
            ["--hub-pressed"] = Rgba(text, 0.13),
            ["--hub-focus-ring"] = $"0 0 0 2px {Hex(bg)}, 0 0 0 4px {Hex(accent)}",

            // Status colours: meaning only, never decoration, and never on their own (add an icon or words).
            ["--hub-danger"] = light ? "#C42B1C" : "#F2545B",
            ["--hub-success"] = light ? "#0E7A3E" : "#3DD68C",
            ["--hub-warning"] = light ? "#9A5B00" : "#F5B83D",

            // Depth: base (bg) -> raised (surface) -> overlay (surface-alt + shadow) -> modal (overlay + scrim).
            ["--hub-radius-large"] = $"{Math.Round(radius * 1.33):0}px",
            ["--hub-highlight"] = light ? "rgba(255,255,255,0)" : "rgba(255,255,255,0.06)",
            ["--hub-shadow-overlay"] = light ? "0 8px 24px rgba(16,18,22,0.14)" : "0 8px 24px rgba(0,0,0,0.45)",
            ["--hub-scrim"] = light ? "rgba(16,18,22,0.32)" : "rgba(0,0,0,0.55)",
            ["--hub-glass"] = Rgba(surface, light ? 0.8 : 0.72),
        };
    }

    /// <summary>
    /// The theme's line colour, moved towards the text colour until it reaches 3:1 against both the background and
    /// the surface (WCAG 1.4.11). Works for any palette the user picks, dark or light.
    /// </summary>
    public static Color LineStrong(Color line, Color text, Color bg, Color surface)
    {
        for (int i = 0; i <= 20; i++)
        {
            var c = Mix(line, text, i / 20.0);
            if (Contrast(c, bg) >= 3 && Contrast(c, surface) >= 3) return c;
        }
        return text;
    }

    /// <summary>WCAG 2 contrast ratio between two colours (1 to 21).</summary>
    public static double Contrast(Color a, Color b)
    {
        double la = RelativeLuminance(a), lb = RelativeLuminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    static double RelativeLuminance(Color c)
    {
        static double Ch(byte v)
        {
            double s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
    }

    static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    static string Rgba(Color c, double alpha) =>
        $"rgba({c.R},{c.G},{c.B},{alpha.ToString("0.##", CultureInfo.InvariantCulture)})";
}
