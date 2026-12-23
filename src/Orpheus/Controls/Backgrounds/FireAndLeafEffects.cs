using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Orpheus.Controls.Backgrounds;

/// <summary>Embers: sparks lifting off a low fire below the window, cooling from the accent to the second accent as they rise.</summary>
public sealed class EmbersEffect : BgEffect
{
    const int Hot = 5;
    int _n;
    double[] _r = Array.Empty<double>();
    Brush _fire = Brushes.Transparent, _fire2 = Brushes.Transparent;
    readonly BitmapSource?[] _glow = new BitmapSource?[2];
    // From pale and hot to cool, by opacity; the sparks are round-ended lines, in three weights.
    Pen[,,] _pens = new Pen[0, 0, 0];
    static readonly double[] Weights = { 1.1, 1.8, 3 };

    public override int Fps => 30;

    protected override void OnPalette()
    {
        static Brush Radial(Color c, double a)
        {
            var b = new RadialGradientBrush();
            foreach (var (at, k) in new[] { (0.0, 1.0), (0.4, 0.35), (1.0, 0.0) }) b.GradientStops.Add(new GradientStop(Palette.WithA(c, (byte)(255 * a * k)), at));
            return Palette.Frozen(b);
        }
        _fire = Radial(P.Accent, 0.55);
        _fire2 = Radial(P.Accent2, 0.3);
        _glow[0] = Bitmaps.Bake(48, dc => dc.DrawEllipse(Radial(P.Accent, 0.6), null, new Point(24, 24), 24, 24));
        _glow[1] = Bitmaps.Bake(48, dc => dc.DrawEllipse(Radial(P.Accent2, 0.6), null, new Point(24, 24), 24, 24));
        var gold = Palette.Lerp(P.Accent, P.Dark ? Color.FromRgb(255, 236, 196) : Color.FromRgb(120, 60, 0), 0.4);
        _pens = new Pen[Hot, Weights.Length, Palette.Steps];
        for (int h = 0; h < Hot; h++)
        {
            double k = h / (Hot - 1.0);
            var c = k < 0.5 ? Palette.Lerp(gold, P.Accent, k * 2) : Palette.Lerp(P.Accent, P.Accent2, k * 2 - 1);
            for (int w = 0; w < Weights.Length; w++)
                for (int i = 0; i < Palette.Steps; i++)
                    _pens[h, w, i] = Palette.Frozen(new Pen(new SolidColorBrush(Palette.WithA(c, (byte)(255 * (i + 1) / Palette.Steps))), Weights[w]) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
        }
    }

    protected override void OnResize()
    {
        _n = (int)Math.Clamp(W * H / 5200, 90, 420);
        _r = new double[_n * 6];
        var r = new Random(7);
        for (int i = 0; i < _r.Length; i++) _r[i] = r.NextDouble();
    }

    protected override void Step(double dt) { }

    public override void Render(DrawingContext dc, double strength)
    {
        if (_pens.Length == 0) return;
        strength = Math.Min(1, strength * 2); // small, sparse things need more to show as much as the others
        dc.PushOpacity(strength);
        dc.DrawEllipse(_fire, null, new Point(W / 2, H * 1.05), W * 0.72, W * 0.3);
        dc.DrawEllipse(_fire2, null, new Point(W * (0.5 + 0.18 * Math.Sin(T * 0.13)), H * 1.05), W * 0.4, W * 0.17);
        dc.Pop();
        for (int i = 0; i < _n; i++)
        {
            double Q(int n) => _r[i * 6 + n];
            double d = Q(0), life = 11 + Q(1) * 15, at = T / life + Q(2), k = at % 1, turn = Math.Floor(at);
            double x = (((Q(3) + turn * 0.381966) % 1) * 1.1 - 0.05) * W + Math.Sin(k * 7 + i) * 26 * (0.4 + d) + Math.Sin(k * 17 + i * 2) * 7;
            double y = H * 1.02 - k * H * (0.6 + 0.7 * Q(4));
            double a = Math.Min(1, k * 8) * Math.Pow(1 - k, 0.8) * (0.75 + 0.25 * Math.Sin(T * 3 * Q(5) + i)) * strength * (1 - 0.6 * Near(new Point(x, y), 110));
            if (!Palette.Visible(a)) continue;
            if (d > 0.72)
            {
                double q = (1 + 2.3 * d * d) * 9;
                dc.PushOpacity(Math.Min(1, a));
                dc.DrawImage(_glow[k > 0.5 ? 1 : 0], new Rect(x - q, y - q, q * 2, q * 2));
                dc.Pop();
            }
            var pen = _pens[Math.Min(Hot - 1, (int)(k * 1.4 * Hot)), d < 0.5 ? 0 : d < 0.85 ? 1 : 2, Palette.Lvl(a * (0.65 + 0.3 * d))];
            dc.DrawLine(pen, new Point(x, y), new Point(x - Math.Cos(k * 7 + i) * 3, y + 3 + 5 * d));
        }
    }
}

/// <summary>
/// Laurel leaves drifting down. The smaller a leaf, the further away it is: there are more of them, and they're slower, fainter
/// and more out of focus. Each colour and distance is drawn once, blurred, and then only placed and turned.
/// </summary>
public sealed class LeavesEffect : BgEffect
{
    const int Tones = 6, Far = 6, Px = 160;
    readonly BitmapSource?[,] _leaf = new BitmapSource?[Tones, Far];
    int _n;
    double[] _r = Array.Empty<double>();

    public override int Fps => 30;

    bool _baked;
    protected override void OnPalette() => _baked = false; // colours arrive one at a time when the theme changes: draw them once

    void Bake()
    {
        _baked = true;
        var hi = P.Dark ? Colors.White : Colors.Black;
        var ramp = new[] { Palette.Lerp(P.Accent, P.Dark ? Color.FromRgb(255, 225, 130) : Color.FromRgb(120, 80, 0), 0.5), P.Accent, P.Accent2, Palette.Lerp(P.Accent2, Color.FromRgb(120, 60, 170), 0.45) };
        var shape = Palette.Frozen(Geometry.Parse("M80,28 C108,57 101,100 80,118 C59,100 52,57 80,28 Z"));
        for (int t = 0; t < Tones; t++)
        {
            double f = t / (Tones - 1.0) * 2.999;
            var c = Palette.Lerp(ramp[(int)f], ramp[(int)f + 1], f % 1);
            var fill = Palette.Frozen(new LinearGradientBrush(Palette.WithA(Palette.Lerp(c, hi, 0.18), 242), Palette.WithA(c, 173), 60));
            var vein = Palette.Frozen(new Pen(new SolidColorBrush(Palette.WithA(Palette.Lerp(c, hi, 0.4), 178)), 2.2));
            for (int b = 0; b < Far; b++)
                _leaf[t, b] = Bitmaps.Bake(Px, dc => { dc.DrawGeometry(fill, null, shape); dc.DrawLine(vein, new Point(80, 38), new Point(80, 131)); }, b == 0 ? 0 : 3 + b / (Far - 1.0) * 25);
        }
    }

    protected override void OnResize()
    {
        _n = (int)Math.Clamp(W * H / 5600, 110, 460);
        _r = new double[_n * 6];
        var r = new Random(11);
        for (int i = 0; i < _r.Length; i++) _r[i] = r.NextDouble();
    }

    protected override void Step(double dt) { }

    public override void Render(DrawingContext dc, double strength)
    {
        if (!_baked) Bake();
        strength = Math.Min(1, strength * 2);
        for (int i = 0; i < _n; i++) // from the furthest to the nearest
        {
            double Q(int n) => _r[i * 6 + n];
            double d = Math.Pow((i + 0.5) / _n, 2.8), s = (8 + 23 * d) / 48;
            double y = (Q(0) * 1.2 * H + T * (5 + 24 * d)) % (H * 1.2) - H * 0.1;
            double x = (Q(1) * 1.15 * W + T * (1.5 + 4 * d)) % (W * 1.15) - W * 0.075 + Math.Sin(T * 0.3 * (0.6 + Q(2)) + i) * (10 + 40 * d);
            double turn = Math.Sin(T * 0.4 + i * 1.9) * 0.8 + Q(3) * Math.PI * 2, flip = 0.3 + 0.7 * Math.Abs(Math.Cos(T * 0.34 * (0.6 + Q(4)) + i));
            double a = strength * (0.62 + 0.3 * Math.Min(1, d * 1.6)) * (1 - 0.5 * Near(new Point(x, y), 130));
            double c = Math.Cos(turn) * s, n = Math.Sin(turn) * s;
            dc.PushTransform(new MatrixTransform(c * flip, n * flip, -n, c, x, y));
            dc.PushOpacity(a);
            dc.DrawImage(_leaf[(int)(Q(5) * Tones), (int)Math.Round((1 - Math.Min(1, d / 0.55)) * (Far - 1))], new Rect(-80, -76, Px, Px));
            dc.Pop();
            dc.Pop();
        }
    }
}

/// <summary>Small pictures drawn once and used many times.</summary>
static class Bitmaps
{
    public static BitmapSource Bake(int size, Action<DrawingContext> draw, double blur = 0)
    {
        var v = new DrawingVisual();
        if (blur > 0) v.Effect = new BlurEffect { Radius = blur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Quality };
        using (var dc = v.RenderOpen()) draw(dc);
        var b = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        b.Render(v);
        return Palette.Frozen(b);
    }
}
