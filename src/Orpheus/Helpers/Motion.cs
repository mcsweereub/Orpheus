using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Orpheus.Helpers;

/// <summary>
/// Small movements for WPF pages, matching the dashboard page's own (layout.js, dash.js). They do nothing when Windows'
/// animation effects are off, and never hold anything up: the page is usable from its first frame.
/// </summary>
public static class Motion
{
    static readonly KeySpline Out = new(0.05, 0.7, 0.1, 1);

    static DoubleAnimationUsingKeyFrames To(double from, double to, int ms, int delay = 0)
    {
        var a = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > 0) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
        a.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + ms)), Out));
        return a;
    }

    /// <summary>Fades something in while it slides the last few pixels into place. Embedded browsers only fade: they can't slide with WPF.</summary>
    public static void Arrive(FrameworkElement e, double x = 0, double y = 8, int ms = 180, int delay = 0)
    {
        if (!SystemParameters.ClientAreaAnimation) return;
        e.BeginAnimation(UIElement.OpacityProperty, To(0, 1, ms, delay));
        if (HasBrowser(e)) return;
        var move = new TranslateTransform();
        e.RenderTransform = move;
        if (x != 0) move.BeginAnimation(TranslateTransform.XProperty, To(x, 0, ms, delay));
        if (y != 0) move.BeginAnimation(TranslateTransform.YProperty, To(y, 0, ms, delay));
    }

    /// <summary>Eases a value from where it is now (used for hovering, so it can turn round half way).</summary>
    public static void Ease(IAnimatable on, DependencyProperty what, double to, int ms = 150)
    {
        if (!SystemParameters.ClientAreaAnimation) ms = 1;
        var a = new DoubleAnimationUsingKeyFrames();
        a.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)), Out));
        on.BeginAnimation(what, a);
    }

    static bool HasBrowser(DependencyObject e)
    {
        if (e is HwndHost) return true;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(e); i++) if (HasBrowser(VisualTreeHelper.GetChild(e, i))) return true;
        return false;
    }
}
