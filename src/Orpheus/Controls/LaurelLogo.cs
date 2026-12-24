using System.Windows;
using System.Windows.Media;
using Orpheus.Services;

namespace Orpheus.Controls;

/// <summary>
/// Orpheus's mark: a laurel wreath fading from the theme's accent up to its second accent, with a pale berry between its tips.
/// In the app it's always drawn in full; scripts/make-icon.ps1 draws the same shapes for the app icon (in Ember's red to gold,
/// as Windows keeps that one inside the program), with fewer, bigger leaves up to 32 px.
/// </summary>
public sealed class LaurelLogo : FrameworkElement
{
    /// <summary>The front leaves from bottom to top, the back leaves and stem, and the berry, in the theme's own colours.</summary>
    static (Color[] Front, Color[] Back, Color Berry) Ink()
    {
        static Color Of(string brush, Color or) => ThemeService.Brush(brush) is SolidColorBrush b ? b.Color : or;
        bool light = Application.Current?.Resources["IsLightTheme"] is true;
        Color a = Of("AccentBrush", Colors.Orange), b = Of("Accent2Brush", Colors.Gold), bg = Of("BgBrush", light ? Colors.White : Colors.Black);
        var front = new[] { ThemeService.Mix(a, Colors.Black, light ? .22 : .26), a, b };
        return (front, front.Select(c => ThemeService.Mix(c, bg, light ? .38 : .34)).ToArray(), ThemeService.Mix(b, light ? Colors.Black : Colors.White, light ? .45 : .72));
    }

    public LaurelLogo()
    {
        IsHitTestVisible = false;
        Action redraw = () => Dispatcher.BeginInvoke(InvalidateVisual);
        Loaded += (_, _) => { ThemeService.ThemeChanged -= redraw; ThemeService.ThemeChanged += redraw; };
        Unloaded += (_, _) => ThemeService.ThemeChanged -= redraw;
    }

    static Color Ramp(Color[] c, double t)
    {
        t = Math.Clamp(t, 0, .9999) * (c.Length - 1);
        int i = (int)t;
        return ThemeService.Mix(c[i], c[i + 1], t - i);
    }

    static StreamGeometry Leaf(double l, double w)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(new Point(0, 0), true, true);
            c.BezierTo(new Point(l * .3, -w), new Point(l * .75, -w), new Point(l, 0), true, true);
            c.BezierTo(new Point(l * .75, w), new Point(l * .3, w), new Point(0, 0), true, true);
        }
        g.Freeze();
        return g;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double size = Math.Min(ActualWidth, ActualHeight);
        if (size < 4) return;
        var (front, back, berry) = Ink();
        dc.PushTransform(new TranslateTransform((ActualWidth - size) / 2, (ActualHeight - size) / 2));
        dc.PushTransform(new ScaleTransform(size / 64, size / 64));
        foreach (int side in new[] { 1, -1 })
        {
            dc.PushTransform(new ScaleTransform(side, 1, 32, 0));
            const int n = 8;
            const double r = 21;
            Point At(double t) => new(32 + r * Math.Cos(t), 33 + r * Math.Sin(t));
            for (int i = 0; i < 20; i++)
                dc.DrawLine(new Pen(new SolidColorBrush(Ramp(back, i / 19.0)), 3.2), At((.52 + .8 * i / 20) * Math.PI), At((.52 + .8 * (i + 1.05) / 20) * Math.PI));
            for (int i = 0; i < n; i++)
            {
                double q = i / (n - 1.0), t = (.56 + .74 * q) * Math.PI, turn = t * 180 / Math.PI + 90, l = 12.5 * (1 - .2 * q);
                void Draw(double angle, double length, double width, Color[] ramp)
                {
                    dc.PushTransform(new TranslateTransform(At(t).X, At(t).Y));
                    dc.PushTransform(new RotateTransform(angle));
                    dc.DrawGeometry(new SolidColorBrush(Ramp(ramp, q)), null, Leaf(length, width));
                    dc.Pop();
                    dc.Pop();
                }
                Draw(turn + 34, l * .86, 2.7, back);
                Draw(turn - 34, l, 2.9, front);
            }
            dc.Pop();
        }
        dc.DrawEllipse(new SolidColorBrush(berry), null, new Point(32, 10), 3.8, 3.8);
        dc.Pop();
        dc.Pop();
    }
}
