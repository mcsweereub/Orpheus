using System.IO;
using System.Windows;
using System.Windows.Media;
using Orpheus.Models;

namespace Orpheus.Helpers;

/// <summary>A font that comes with Orpheus: its family name, file prefix in Assets/fonts and the weights shipped (0 = one weight).</summary>
public sealed record HubFont(string Name, string File, int Regular, int Bold, bool Mono = false)
{
    public IEnumerable<(string File, int Weight)> Files()
    {
        yield return ($"{File}-{Regular}.ttf", Regular);
        if (Bold > 0) yield return ($"{File}-{Bold}.ttf", Bold);
    }
}

/// <summary>Three fonts picked to work together: titles, text, and numbers and code.</summary>
public sealed record FontPairing(string Name, string Heading, string Text, string Numbers, string Note);

/// <summary>
/// The fonts inside the exe (all under the SIL Open Font License; the licences are next to them in Assets/fonts). WPF
/// reads them from the exe's resources; web pages get them from /__hub-fonts/, so nothing is installed or downloaded.
/// </summary>
public static class HubFonts
{
    public const string WebFolder = "__hub-fonts/";

    public static readonly IReadOnlyList<HubFont> All = new HubFont[]
    {
        new("Oxanium", "Oxanium", 400, 600), new("Chakra Petch", "ChakraPetch", 400, 600), new("Space Grotesk", "SpaceGrotesk", 400, 600),
        new("Sora", "Sora", 400, 600), new("Exo 2", "Exo2", 400, 600), new("Tektur", "Tektur", 500, 600), new("Rajdhani", "Rajdhani", 500, 600),
        new("Orbitron", "Orbitron", 500, 700), new("Michroma", "Michroma", 400, 0), new("Saira", "Saira", 400, 600),
        new("Red Hat Display", "RedHatDisplay", 500, 700),
        new("Geist", "Geist", 400, 600), new("Inter", "Inter", 400, 600), new("IBM Plex Sans", "IBMPlexSans", 400, 600),
        new("Manrope", "Manrope", 400, 600), new("Titillium Web", "TitilliumWeb", 400, 600), new("Lexend", "Lexend", 400, 600),
        new("JetBrains Mono", "JetBrainsMono", 400, 600, true), new("Geist Mono", "GeistMono", 400, 600, true),
        new("IBM Plex Mono", "IBMPlexMono", 400, 600, true), new("Space Mono", "SpaceMono", 400, 700, true),
        new("Share Tech Mono", "ShareTechMono", 400, 0, true), new("Sometype Mono", "SometypeMono", 400, 600, true),
        new("Martian Mono", "MartianMono", 400, 600, true), new("Red Hat Mono", "RedHatMono", 400, 600, true),
    };

    /// <summary>The first is the default. Each was compared at real sizes: a characterful title font over text that stays easy to read.</summary>
    public static readonly IReadOnlyList<FontPairing> Pairings = new FontPairing[]
    {
        new("Signal", "Oxanium", "Geist", "JetBrains Mono", "Squared-off titles, clean text"),
        new("Circuit", "Chakra Petch", "IBM Plex Sans", "IBM Plex Mono", "Cut corners, engineered"),
        new("Orbit", "Space Grotesk", "Inter", "Space Mono", "Geometric with quirks"),
        new("Lumen", "Sora", "Manrope", "Geist Mono", "Soft and wide"),
        new("Vector", "Exo 2", "Exo 2", "Share Tech Mono", "One sci-fi family throughout"),
        new("Blocks", "Tektur", "Titillium Web", "Sometype Mono", "Chunky, game-like titles"),
        new("Cockpit", "Rajdhani", "Titillium Web", "Share Tech Mono", "Narrow instrument panel"),
        new("Deep space", "Orbitron", "Lexend", "Martian Mono", "Full science fiction"),
        new("Wide", "Michroma", "Geist", "Geist Mono", "Extra-wide titles"),
        new("Slipstream", "Saira", "Saira", "Red Hat Mono", "Fast and slightly condensed"),
        new("Quiet", "Red Hat Display", "Geist", "Red Hat Mono", "Modern without the sci-fi"),
        new("Terminal", "JetBrains Mono", "Geist Mono", "JetBrains Mono", "Fixed-width everywhere"),
        new("Windows", "Segoe UI Variable Display", "Segoe UI Variable Text", "Cascadia Mono", "The look Windows uses"),
    };

    public static HubFont? Find(string? name) => All.FirstOrDefault(f => string.Equals(f.Name, name?.Trim(), StringComparison.OrdinalIgnoreCase));

    static readonly Uri Pack = new("pack://application:,,,/");

    /// <summary>The font for WPF: Orpheus's own copy when it has one, otherwise the installed one, then the fallback list.</summary>
    public static FontFamily Family(string? name, string fallback)
    {
        var n = name?.Trim() ?? "";
        try
        {
            if (Find(n) is { } own) return new FontFamily(Pack, $"./Assets/fonts/#{own.Name}, {fallback}");
            return new FontFamily(n.Length == 0 ? fallback : n + ", " + fallback);
        }
        catch (Exception ex) when (ex is ArgumentException or UriFormatException) { return new FontFamily(fallback); }
    }

    /// <summary>A font file from the exe, only if it's one of ours.</summary>
    public static Stream? Open(string file) =>
        All.Any(f => f.Files().Any(x => x.File == file))
            ? Application.GetResourceStream(new Uri("Assets/fonts/" + file, UriKind.Relative))?.Stream : null;

    public static string Heading(ThemeSettings t) => string.IsNullOrWhiteSpace(t.HeadingFont) ? t.FontFamily : t.HeadingFont;
    public static string Numbers(ThemeSettings t) => string.IsNullOrWhiteSpace(t.NumberFont) ? "Cascadia Mono" : t.NumberFont;
}
