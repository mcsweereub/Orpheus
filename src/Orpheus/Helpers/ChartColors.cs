using System.Windows.Media;

namespace Orpheus.Helpers;

/// <summary>
/// Works out three graph colours from a theme's two accents, so any theme (yours included) gets lines that can be told
/// apart. Colours are picked in OKLCH at a readable lightness, near each accent's own hue, then nudged until every pair
/// is far enough apart for full-colour, red-blind and green-blind sight, and each is at least 3:1 on the panel.
/// </summary>
public static class ChartColors
{
    // How far apart two colours must be (distance in OKLab x 100): 15 in normal sight, 8 when colour blindness is simulated.
    const double NormalGap = 15, BlindGap = 8;

    static readonly double[] DarkL = { 0.67, 0.62, 0.57, 0.53 }, LightL = { 0.55, 0.50, 0.60, 0.46 };
    static readonly double[] Near = { 0, 8, -8, 16, -16 };
    static readonly double[] Wide = Enumerable.Range(0, 37).Select(i => (i + 1) / 2 * 10.0 * (i % 2 == 0 ? -1 : 1)).ToArray();

    // Machado, Oliveira & Fernandes (2009), full red-blind and green-blind, in linear RGB.
    static readonly double[,] RedBlind = { { .152286, 1.052583, -.204868 }, { .114503, .786281, .099216 }, { -.003882, -.048116, 1.051998 } };
    static readonly double[,] GreenBlind = { { .367322, .860646, -.227968 }, { .280085, .672501, .047413 }, { -.01182, .04294, .968881 } };

    public static (Color C1, Color C2, Color C3) Derive(Color accent, Color accent2, Color surface, bool light)
    {
        var ls = light ? LightL : DarkL;
        Color Pick(double hue, double[] offsets, Func<Color, double> score)
        {
            Color best = default; double top = double.MinValue;
            foreach (var o in offsets)
                for (int i = 0; i < ls.Length; i++)
                {
                    var c = FromOklch(ls[i], 0.17, hue + o);
                    var lab = Lab(Linear(c));
                    if (Math.Sqrt(lab[1] * lab[1] + lab[2] * lab[2]) < 0.103 || DesignTokens.Contrast(c, surface) < 3.05) continue;
                    double s = Math.Min(score(c), 1.2) - Math.Abs(o) / 1000 - i / 50.0;
                    if (s > top) { top = s; best = c; }
                }
            return top == double.MinValue ? (light ? Color.FromRgb(0x44, 0x68, 0xD3) : Color.FromRgb(0x2C, 0x99, 0xF8)) : best;
        }
        var c1 = Pick(Hue(accent, 240), Near, _ => 1.2);
        var c2 = Pick(Hue(accent2, 0), Wide, c => Apart(c, c1));
        var c3 = Pick(Hue(c1, 0) + 180, Wide, c => Math.Min(Apart(c, c1), Apart(c, c2)));
        return (c1, c2, c3);
    }

    /// <summary>A partner for a theme that only has one accent: its hue turned a fifth of the way round.</summary>
    public static Color SecondAccent(Color accent, bool light) => FromOklch(light ? 0.52 : 0.76, 0.16, Hue(accent, 240) + 70);

    // The focal colour: for the one thing to look at first. The rule is that its hue is more than 120 and less than 240
    // degrees round the colour wheel from the main accent, so it never reads as another shade of the theme.
    const double Least = 122, Most = 238; // a little inside, because screens round colours

    /// <summary>Where the allowed hues start, and how many degrees they cover. A grey accent has no hue: the second one counts, or none.</summary>
    public static (double From, double Width) FocalArc(Color accent, Color accent2) =>
        !Grey(accent) ? ((Hsl(accent) + Least) % 360, Most - Least) : !Grey(accent2) ? ((Hsl(accent2) + Least) % 360, Most - Least) : (0, 359);

    /// <summary>The nearest hue the rule allows.</summary>
    static double Within(double hue, (double From, double Width) arc)
    {
        double past = (hue - arc.From + 360) % 360;
        return past <= arc.Width ? hue : past - arc.Width < 360 - past ? (arc.From + arc.Width) % 360 : arc.From;
    }

    public static bool FocalAllowed(Color c, Color accent, Color accent2) => !Grey(c) && (Hsl(c) - FocalArc(accent, accent2).From + 360) % 360 is var past && (past < FocalArc(accent, accent2).Width + 2 || past > 358);

    /// <summary>
    /// The focal colour to show: yours, moved to the nearest hue the rule allows and made light (or dark) enough to read as a
    /// headline; or, with none chosen, the hue straight across the wheel from the middle of the two accents.
    /// </summary>
    public static Color Focal(Color? chosen, Color accent, Color accent2, Color bg, bool light)
    {
        var arc = FocalArc(accent, accent2);
        if (chosen is not { } c || Grey(c))
        {
            double x = Hsl(Grey(accent) ? accent2 : accent), y = Hsl(Grey(accent2) ? accent : accent2);
            return FocalAt(Within((x + ((y - x + 540) % 360 - 180) / 2 + 540) % 360, arc), bg, light);
        }
        double hue = Within(Hsl(c), arc), max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0, min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
        double l = (max + min) / 2, s = (max - min) / (1 - Math.Abs(2 * l - 1));
        if (FocalAllowed(c, accent, accent2) && DesignTokens.Contrast(c, bg) >= 6) return c;
        (s, l) = (Math.Max(s, .4), Math.Clamp(l, .1, .9)); // a washed-out colour has hardly any hue left to stand out with
        c = FromHsl(hue, s, l);
        while (DesignTokens.Contrast(c, bg) < 6 && l is > .05 and < .95) c = FromHsl(hue, s, l += light ? -.02 : .02);
        return c;
    }

    /// <summary>This hue, light (or dark) enough to read as a headline.</summary>
    public static Color FocalAt(double hue, Color bg, bool light)
    {
        Color c = default;
        foreach (var l in light ? new[] { .36, .32, .28, .24, .2 } : [.62, .66, .7, .75, .8, .85])
        {
            c = FromHsl(hue, light ? .9 : .85, l);
            if (DesignTokens.Contrast(c, bg) >= (light ? 6 : 8)) break;
        }
        return c;
    }

    /// <summary>Up to six focal colours to suggest: spread evenly over the allowed hues that aren't close to the second accent either.</summary>
    public static List<Color> FocalIdeas(Color accent, Color accent2, Color bg, bool light)
    {
        var (from, width) = FocalArc(accent, accent2);
        var hues = Enumerable.Range(0, (int)width + 1).Select(i => (from + i) % 360).Where(h => Grey(accent2) || Turn(h, Hsl(accent2)) >= 30).ToList();
        int n = Math.Clamp(hues.Count / 11, 2, 6);
        return Enumerable.Range(0, n).Select(i => FocalAt(hues[i * (hues.Count - 1) / (n - 1)], bg, light)).ToList();
    }

    /// <summary>Degrees from the start of the allowed hues.</summary>
    public static double FocalPlace(Color c, Color accent, Color accent2) => (Hsl(c) - FocalArc(accent, accent2).From + 360) % 360;

    static double Turn(double a, double b) => Math.Abs((a - b + 540) % 360 - 180);

    /// <summary>An everyday name for a hue.</summary>
    public static string HueName(Color c) => Hsl(c) switch
    {
        < 10 or >= 350 => "Red", < 22 => "Coral", < 36 => "Orange", < 50 => "Amber", < 65 => "Yellow", < 88 => "Lime", < 112 => "Leaf", < 140 => "Green",
        < 158 => "Emerald", < 174 => "Mint", < 190 => "Cyan", < 207 => "Sky", < 223 => "Azure", < 240 => "Blue", < 257 => "Indigo", < 274 => "Violet",
        < 292 => "Purple", < 314 => "Magenta", < 335 => "Pink", _ => "Rose",
    };

    public static bool Grey(Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B)) < 16;

    static double Hsl(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0, max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
        return d == 0 ? 210 : 60 * (max == r ? ((g - b) / d + 6) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4);
    }

    static Color FromHsl(double h, double s, double l)
    {
        byte Ch(double n) { double k = (n + h / 30) % 12, a = s * Math.Min(l, 1 - l); return (byte)Math.Round(255 * (l - a * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1)))); }
        return Color.FromRgb(Ch(0), Ch(8), Ch(4));
    }

    /// <summary>1 or more: these two can be told apart by everyone the check covers.</summary>
    public static double Apart(Color a, Color b)
    {
        double[] x = Linear(a), y = Linear(b);
        return Math.Min(Gap(x, y) / NormalGap, Math.Min(Gap(See(x, RedBlind), See(y, RedBlind)), Gap(See(x, GreenBlind), See(y, GreenBlind))) / BlindGap);
    }

    static double Gap(double[] x, double[] y)
    {
        double[] a = Lab(x), b = Lab(y);
        return 100 * Math.Sqrt(Math.Pow(a[0] - b[0], 2) + Math.Pow(a[1] - b[1], 2) + Math.Pow(a[2] - b[2], 2));
    }

    static double[] See(double[] c, double[,] m) =>
        Enumerable.Range(0, 3).Select(i => Math.Clamp(m[i, 0] * c[0] + m[i, 1] * c[1] + m[i, 2] * c[2], 0, 1)).ToArray();

    static double Hue(Color c, double ifGrey)
    {
        var l = Lab(Linear(c));
        return Math.Sqrt(l[1] * l[1] + l[2] * l[2]) < 0.04 ? ifGrey : (Math.Atan2(l[2], l[1]) * 180 / Math.PI + 360) % 360;
    }

    static double[] Linear(Color c)
    {
        static double Ch(byte b) { double v = b / 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        return [Ch(c.R), Ch(c.G), Ch(c.B)];
    }

    static double[] Lab(double[] c)
    {
        double l = Math.Cbrt(.4122214708 * c[0] + .5363325363 * c[1] + .0514459929 * c[2]);
        double m = Math.Cbrt(.2119034982 * c[0] + .6806995451 * c[1] + .1073969566 * c[2]);
        double s = Math.Cbrt(.0883024619 * c[0] + .2817188376 * c[1] + .6299787005 * c[2]);
        return
        [
            .2104542553 * l + .793617785 * m - .0040720468 * s,
            1.9779984951 * l - 2.428592205 * m + .4505937099 * s,
            .0259040371 * l + .7827717662 * m - .808675766 * s,
        ];
    }

    /// <summary>The colour at this lightness, chroma and hue, with the chroma lowered until a screen can show it.</summary>
    static Color FromOklch(double L, double C, double H)
    {
        for (; C > 0; C -= 0.005)
        {
            double a = C * Math.Cos(H * Math.PI / 180), b = C * Math.Sin(H * Math.PI / 180);
            double l = Math.Pow(L + .3963377774 * a + .2158037573 * b, 3), m = Math.Pow(L - .1055613458 * a - .0638541728 * b, 3),
                   s = Math.Pow(L - .0894841775 * a - 1.291485548 * b, 3);
            double[] c =
            [
                4.0767416621 * l - 3.3077115913 * m + .2309699292 * s,
                -1.2684380046 * l + 2.6097574011 * m - .3413193965 * s,
                -.0041960863 * l - .7034186147 * m + 1.707614701 * s,
            ];
            if (c.Any(v => v < -1e-4 || v > 1.0001)) continue;
            static byte Ch(double v)
            {
                v = Math.Clamp(v, 0, 1);
                return (byte)Math.Round(255 * (v <= .0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - .055));
            }
            return Color.FromRgb(Ch(c[0]), Ch(c[1]), Ch(c[2]));
        }
        return Colors.Gray;
    }
}
