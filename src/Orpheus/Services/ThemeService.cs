using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orpheus.Interop;
using Orpheus.Models;

namespace Orpheus.Services;

public static class ThemeService
{
    public static event Action? ThemeChanged;

    static string? _imgPath;
    static ImageSource? _img;

    public static bool TryParseColor(string? hex, out Color c)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex))
            {
                var s = hex.Trim();
                if (!s.StartsWith('#')) s = "#" + s;
                c = (Color)ColorConverter.ConvertFromString(s);
                return true;
            }
        }
        catch { }
        c = default;
        return false;
    }

    public static Color ParseColor(string? hex, Color fallback) => TryParseColor(hex, out var c) ? c : fallback;
    public static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    public static double Luminance(Color c) => (0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B) / 255.0;
    static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);

    static SolidColorBrush B(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public static void Apply(ThemeSettings t)
    {
        var r = Application.Current.Resources;
        var bg = ParseColor(t.Background, Colors.Black);
        var surface = ParseColor(t.Surface, Colors.Black);
        var alt = ParseColor(t.SurfaceAlt, Colors.Black);
        var line = ParseColor(t.Line, Colors.Gray);
        var text = ParseColor(t.Text, Colors.White);
        var sub = ParseColor(t.SubText, Colors.Gray);
        var accent = ParseColor(t.Accent, Colors.CornflowerBlue);
        bool light = Luminance(bg) > 0.5;

        // Roles added with the Instrument schemes. Themes saved before them leave these empty, so work them out.
        var hover = ParseColor(t.Hover, Mix(surface, text, 0.05));
        var track = ParseColor(t.Track, Mix(surface, line, 0.5));
        var lineStrong = ParseColor(t.LineStrong, Helpers.DesignTokens.LineStrong(line, text, bg, surface));
        var accent2 = ParseColor(t.Accent2, Helpers.ChartColors.SecondAccent(accent, light));
        var onAccent = ParseColor(t.OnAccent, OnAccent(accent, accent2));
        var (c1, c2, c3) = Helpers.ChartColors.Derive(accent, accent2, surface, light);
        c1 = ParseColor(t.Chart1, c1); c2 = ParseColor(t.Chart2, c2); c3 = ParseColor(t.Chart3, c3);
        var text2 = ParseColor(t.Text2, Mix(text, sub, 0.5));
        var faint = ParseColor(t.Faint, sub);
        var warning = ParseColor(t.Warning, ParseColor(light ? "#9A5B00" : "#F5B83D", Colors.Orange));
        var success = ParseColor(t.Success, ParseColor(light ? "#0E7A3E" : "#3DD68C", Colors.Green));
        var danger = ParseColor(t.Danger, ParseColor(light ? "#C42B1C" : "#F2545B", Colors.Red));

        r["IsLightTheme"] = light;
        r["BgColor"] = bg;
        r["TextColor"] = text;
        r["AccentColor"] = accent;
        r["BgBrush"] = B(bg);
        // Panels are always opaque: background images and effects show around them, never through them.
        r["SurfaceBrush"] = B(surface);
        r["SurfaceAltBrush"] = B(alt);
        r["SurfaceSolidBrush"] = B(surface);
        r["LineBrush"] = B(line);
        r["LineStrongBrush"] = B(lineStrong);
        r["TrackBrush"] = B(track);
        r["TextBrush"] = B(text);
        r["Text2Brush"] = B(text2);
        r["SubTextBrush"] = B(sub);
        r["FaintBrush"] = B(faint);
        r["AccentBrush"] = B(accent);
        r["Accent2Brush"] = B(accent2);
        r["Accent3Brush"] = B(Helpers.ChartColors.Focal(TryParseColor(t.Accent3, out var focal) ? focal : null, accent, accent2, bg, light)); // for the one thing to look at first
        // The page you're on, in the sidebar: a pane of clear glass, lighter at the top, with a lit edge. No colour of its own.
        r["GlassBrush"] = light ? Fade(Colors.White, 0x99, 0x40) : Fade(Colors.White, 0x12, 0x05);
        r["GlassEdgeBrush"] = light ? Fade(text, 0x14, 0x22) : Fade(Colors.White, 0x2E, 0x0C);
        r["Chart1Brush"] = B(c1); r["Chart2Brush"] = B(c2); r["Chart3Brush"] = B(c3);
        r["AccentSoftBrush"] = B(WithAlpha(accent, 0x30));
        r["AccentGlowBrush"] = B(WithAlpha(accent, 0x2E));
        // Hover and pressed are see-through so they work on any surface; HoverSolid is the scheme's own hover step.
        r["HoverBrush"] = B(WithAlpha(text, 0x12));
        r["HoverSolidBrush"] = B(hover);
        r["PressedBrush"] = B(WithAlpha(text, 0x22));
        r["OnAccentBrush"] = B(onAccent);
        r["WarningBrush"] = B(warning);
        r["SuccessBrush"] = B(success);
        r["DangerBrush"] = B(danger);
        r["OffBrush"] = B(Mix(faint, bg, 0.35)); // stopped / idle dots: present but quiet
        r["Radius"] = new CornerRadius(t.CornerRadius);
        r["RadiusSmall"] = new CornerRadius(Math.Round(t.CornerRadius * 0.6));

        r["HubFont"] = Helpers.HubFonts.Family(t.FontFamily, ThemePresets.WindowsFont);
        r["HeadingFont"] = Helpers.HubFonts.Family(Helpers.HubFonts.Heading(t), ThemePresets.WindowsFont);
        r["MonoFont"] = Helpers.HubFonts.Family(Helpers.HubFonts.Numbers(t), ThemePresets.MonoFont);
        r["HubFontNames"] = new[] { t.FontFamily, Helpers.HubFonts.Heading(t), Helpers.HubFonts.Numbers(t) };

        var img = LoadImage(t.BackgroundImage);
        if (img != null) r["BgImage"] = img; else r.Remove("BgImage");
        r["BgImageOpacity"] = Math.Clamp(t.BackgroundImageOpacity, 0, 1);
        r["BgEffect"] = Controls.Backgrounds.BackgroundEffects.IsKnown(t.BackgroundEffect) ? t.BackgroundEffect : "none";
        r["BgEffectStrength"] = Math.Clamp(t.BackgroundEffectStrength, 0.1, 1);

        foreach (Window w in Application.Current.Windows) ApplyChrome(w);
        ThemeChanged?.Invoke();
    }

    /// <summary>Near-black or white, whichever reads better across the whole blend of the two accents.</summary>
    static Color OnAccent(Color a, Color b)
    {
        double Worst(Color t) => Math.Min(Helpers.DesignTokens.Contrast(t, a), Helpers.DesignTokens.Contrast(t, b));
        var dark = Color.FromRgb(0x0B, 0x07, 0x05);
        return Worst(dark) >= Worst(Colors.White) ? dark : Colors.White;
    }

    /// <summary>One colour, more see-through towards the bottom (or the top).</summary>
    static LinearGradientBrush Fade(Color c, byte top, byte bottom)
    {
        var g = new LinearGradientBrush(WithAlpha(c, top), WithAlpha(c, bottom), new Point(0, 0), new Point(0, 1));
        g.Freeze();
        return g;
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromRgb(
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));

    /// <summary>A theme brush by resource key (for code that can't use a resource reference).</summary>
    public static Brush Brush(string key) =>
        Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

    static ImageSource? LoadImage(string? path)
    {
        // Loaded automatically at startup, so never follow a network path (see PathSafety).
        if (string.IsNullOrWhiteSpace(path) || PathSafety.IsRemote(path) || !File.Exists(path)) return null;
        if (path == _imgPath) return _img;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.UriSource = new Uri(path);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 2560;
            bi.EndInit();
            bi.Freeze();
            _imgPath = path;
            _img = bi;
            return bi;
        }
        catch { return null; }
    }

    /// <summary>Colours the native title bar to match the theme (Windows 11).</summary>
    public static void ApplyChrome(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        var r = Application.Current.Resources;
        var bg = r["BgColor"] is Color b ? b : Colors.Black;
        var text = r["TextColor"] is Color t ? t : Colors.White;
        try
        {
            int dark = Luminance(bg) < 0.5 ? 1 : 0;
            Native.DwmSetWindowAttribute(hwnd, 20, ref dark, 4);          // immersive dark mode
            int caption = bg.R | (bg.G << 8) | (bg.B << 16);
            Native.DwmSetWindowAttribute(hwnd, 35, ref caption, 4);       // caption colour
            int captionText = text.R | (text.G << 8) | (text.B << 16);
            Native.DwmSetWindowAttribute(hwnd, 36, ref captionText, 4);   // caption text colour
        }
        catch { }
    }

    /// <summary>Hooks a window so it gets themed chrome when created.</summary>
    public static void Attach(Window w) => w.SourceInitialized += (_, _) => ApplyChrome(w);
}
