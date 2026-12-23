using System.Windows;
using System.Windows.Media;
using Orpheus.Services;

namespace Orpheus.Controls;

/// <summary>
/// Orpheus's mark: a laurel wreath fading from deep red up to gold, with a pale berry between its tips. In the app it's always
/// drawn in full; scripts/make-icon.ps1 draws the same shapes for the app icon, with fewer, bigger leaves up to 32 px.
/// </summary>
public sealed class LaurelLogo : FrameworkElement
{
    static readonly string[][] OnDark = [["#D23C3C", "#FF8A3D", "#FFD37A"], ["#8E2430", "#C4581F", "#D69A3C"], ["#FFF0CF"]];
    static readonly string[][] OnLight = [["#9E1F2C", "#C24E08", "#B9820F"], ["#C95B62", "#E48A4F", "#D9AE4E"], ["#7A2E02"]];

    public LaurelLogo()
    {
        IsHitTestVisible = false;
        Action redraw = () => Dispatcher.BeginInvoke(InvalidateVisual);
        Loaded += (_, _) => { ThemeService.ThemeChanged -= redraw; ThemeService.ThemeChanged += redraw; };
        Unloaded += (_, _) => ThemeService.ThemeChanged -= redraw;
    }

    static Color Ramp(string[] c, double t)
    {
        t = Math.Clamp(t, 0, .9999) * (c.Length - 1);
        int i = (int)t;
        return ThemeService.Mix(ThemeService.ParseColor(c[i], Colors.Orange), ThemeService.ParseColor(c[i + 1], Colors.Orange), t - i);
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
        var ink = Application.Current?.Resources["IsLightTheme"] is true ? OnLight : OnDark;
        dc.PushTransform(new TranslateTransform((ActualWidth - size) / 2, (ActualHeight - size) / 2));
        dc.PushTransform(new ScaleTransform(size / 64, size / 64));
        foreach (int side in new[] { 1, -1 })
        {
            dc.PushTransform(new ScaleTransform(side, 1, 32, 0));
            const int n = 8;
            const double r = 21;
            Point At(double t) => new(32 + r * Math.Cos(t), 33 + r * Math.Sin(t));
            for (int i = 0; i < 20; i++)
                dc.DrawLine(new Pen(new SolidColorBrush(Ramp(ink[1], i / 19.0)), 3.2), At((.52 + .8 * i / 20) * Math.PI), At((.52 + .8 * (i + 1.05) / 20) * Math.PI));
            for (int i = 0; i < n; i++)
            {
                double q = i / (n - 1.0), t = (.56 + .74 * q) * Math.PI, turn = t * 180 / Math.PI + 90, l = 12.5 * (1 - .2 * q);
                void Draw(double angle, double length, double width, string[] ramp)
                {
                    dc.PushTransform(new TranslateTransform(At(t).X, At(t).Y));
                    dc.PushTransform(new RotateTransform(angle));
                    dc.DrawGeometry(new SolidColorBrush(Ramp(ramp, q)), null, Leaf(length, width));
                    dc.Pop();
                    dc.Pop();
                }
                Draw(turn + 34, l * .86, 2.7, ink[1]);
                Draw(turn - 34, l, 2.9, ink[0]);
            }
            dc.Pop();
        }
        dc.DrawEllipse(new SolidColorBrush(ThemeService.ParseColor(ink[2][0], Colors.White)), null, new Point(32, 10), 3.8, 3.8);
        dc.Pop();
        dc.Pop();
    }
}
