using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Orpheus.Helpers;

/// <summary>
/// The app's movements. Everything here does nothing but set the end state when Windows' animation effects are off, and
/// never holds anything up: the page is usable from its first frame.
/// <para>
/// Control styles (Themes/Styles.xaml) use the attached properties: a trigger sets <c>h:Motion.FadeTo</c>,
/// <c>ScaleTo</c>, <c>ScaleYTo</c> or <c>SlideTo</c> on a part of the template and the part eases there, so states are
/// declared once and the "is motion allowed?" question is asked in one place.
/// </para>
/// </summary>
public static class Motion
{
    static readonly KeySpline Out = new(0.05, 0.7, 0.1, 1);

    static bool? _override;

    static Motion() => SystemParameters.StaticPropertyChanged += (_, e) =>
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) EnabledChanged?.Invoke();
    };

    /// <summary>Windows' "Animation effects" setting.</summary>
    public static bool Enabled => _override ?? SystemParameters.ClientAreaAnimation;

    /// <summary>Raised when <see cref="Enabled"/> changes. It's static: unsubscribe when you leave the screen.</summary>
    public static event Action? EnabledChanged;

    /// <summary>For tests and captures: pretend animation effects are on or off (null: ask Windows).</summary>
    internal static bool? Override
    {
        get => _override;
        set { _override = value; EnabledChanged?.Invoke(); }
    }

    // ---------- Attached properties for control templates ----------

    /// <summary>Opacity: 100ms on the way up, 150ms on the way down.</summary>
    public static readonly DependencyProperty FadeToProperty = Target("FadeTo", 1.0, (e, from, to) =>
        Run(e, e, UIElement.OpacityProperty, to, to > from ? "DurationInstant" : "DurationFast", "EaseOut", OnScreen(e)));

    /// <summary>Uniform scale (hover, press). Always 1 when motion is off.</summary>
    public static readonly DependencyProperty ScaleToProperty = Target("ScaleTo", 1.0, (e, _, to) =>
    {
        var s = Transform<ScaleTransform>(e);
        double end = Enabled ? to : 1;
        var time = to == 1 ? "DurationFast" : "DurationInstant";
        Run(e, s, ScaleTransform.ScaleXProperty, end, time, "EaseOut", OnScreen(e));
        Run(e, s, ScaleTransform.ScaleYProperty, end, time, "EaseOut", OnScreen(e));
    });

    /// <summary>Height only, a little slower: the sidebar's edge growing in. Always 1 when motion is off.</summary>
    public static readonly DependencyProperty ScaleYToProperty = Target("ScaleYTo", 1.0, (e, _, to) =>
        Run(e, Transform<ScaleTransform>(e), ScaleTransform.ScaleYProperty, Enabled ? to : 1, "DurationNormal", "EaseOut", OnScreen(e)));

    /// <summary>Horizontal position (the switch's knob). It still moves when motion is off, but at once.</summary>
    public static readonly DependencyProperty SlideToProperty = Target("SlideTo", 0.0, (e, _, to) =>
        Run(e, Transform<TranslateTransform>(e), TranslateTransform.XProperty, to, "DurationInstant", "EaseStandard", OnScreen(e)));

    /// <summary>
    /// Fades a popup's content in each time it opens, sliding it down this many pixels (0: fade only). Upwards for a
    /// menu that opens above its button.
    /// </summary>
    public static readonly DependencyProperty AppearFromProperty = DependencyProperty.RegisterAttached("AppearFrom",
        typeof(double), typeof(Motion), new PropertyMetadata(double.NaN, (d, e) =>
        {
            var el = (FrameworkElement)d;
            el.IsVisibleChanged -= Reopened;
            el.Loaded -= Opened;
            if (double.IsNaN((double)e.NewValue)) return;
            el.IsVisibleChanged += Reopened; // later openings
            el.Loaded += Opened;             // the first: it's already visible by the time the template sets this
        }));

    public static double GetFadeTo(DependencyObject d) => (double)d.GetValue(FadeToProperty);
    public static void SetFadeTo(DependencyObject d, double v) => d.SetValue(FadeToProperty, v);
    public static double GetScaleTo(DependencyObject d) => (double)d.GetValue(ScaleToProperty);
    public static void SetScaleTo(DependencyObject d, double v) => d.SetValue(ScaleToProperty, v);
    public static double GetScaleYTo(DependencyObject d) => (double)d.GetValue(ScaleYToProperty);
    public static void SetScaleYTo(DependencyObject d, double v) => d.SetValue(ScaleYToProperty, v);
    public static double GetSlideTo(DependencyObject d) => (double)d.GetValue(SlideToProperty);
    public static void SetSlideTo(DependencyObject d, double v) => d.SetValue(SlideToProperty, v);
    public static double GetAppearFrom(DependencyObject d) => (double)d.GetValue(AppearFromProperty);
    public static void SetAppearFrom(DependencyObject d, double v) => d.SetValue(AppearFromProperty, v);

    static DependencyProperty Target(string name, double def, Action<FrameworkElement, double, double> changed) =>
        DependencyProperty.RegisterAttached(name, typeof(double), typeof(Motion), new PropertyMetadata(def,
            (d, e) => changed((FrameworkElement)d, (double)e.OldValue, (double)e.NewValue)));

    /// <summary>
    /// Visible and already laid out. A part that is only now being created takes its state at once, or every page would
    /// open with its controls fading from their defaults.
    /// </summary>
    static bool OnScreen(FrameworkElement e) => e.IsVisible && e.RenderSize.Width > 0;

    /// <summary>The element's own transform of this kind (templates' transforms can be frozen, so it's made here).</summary>
    static T Transform<T>(FrameworkElement e) where T : Transform, new()
    {
        if (e.RenderTransform is T { IsFrozen: false } t) return t;
        t = new T();
        e.RenderTransform = t;
        return t;
    }

    /// <summary>
    /// Sets a value, easing from where it is now (so it can turn round half way). Durations and curves are the design
    /// tokens, found from <paramref name="owner"/>; with no tokens, not on screen or motion off, it just jumps.
    /// </summary>
    static void Run(FrameworkElement owner, DependencyObject on, DependencyProperty what, double to, string duration, string ease, bool visible)
    {
        double from = (double)on.GetValue(what);
        var animatable = (IAnimatable)on;
        animatable.BeginAnimation(what, null);
        on.SetValue(what, to);
        if (!Enabled || !visible || from == to || owner.TryFindResource(duration) is not Duration time) return;
        var a = new DoubleAnimationUsingKeyFrames { Duration = time, FillBehavior = FillBehavior.Stop };
        a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromPercent(0)));
        a.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromPercent(1), owner.TryFindResource(ease) as KeySpline ?? Out));
        animatable.BeginAnimation(what, a);
    }

    static void Opened(object sender, RoutedEventArgs args) => Appear((FrameworkElement)sender);

    static void Reopened(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is true) Appear((FrameworkElement)sender);
    }

    static void Appear(FrameworkElement e)
    {
        if (!Enabled || e.TryFindResource("DurationFast") is not Duration time) return;
        var curve = e.TryFindResource("EaseOut") as KeySpline ?? Out;
        DoubleAnimationUsingKeyFrames From(double from, double to)
        {
            var a = new DoubleAnimationUsingKeyFrames { Duration = time, FillBehavior = FillBehavior.Stop };
            a.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromPercent(0)));
            a.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromPercent(1), curve));
            return a;
        }
        // The base value: both events can fire for one opening, and the current opacity is then the first fade's 0.
        e.BeginAnimation(UIElement.OpacityProperty, From(0, (double)e.GetAnimationBaseValue(UIElement.OpacityProperty)));
        double y = GetAppearFrom(e);
        if (y == 0) return;
        if (e.TemplatedParent is System.Windows.Controls.ContextMenu { Placement: PlacementMode.Top }) y = -y;
        Transform<TranslateTransform>(e).BeginAnimation(TranslateTransform.YProperty, From(y, 0));
    }

    // ---------- Page movements, matching the dashboard page's own (layout.js, dash.js) ----------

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
        if (!Enabled) return;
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
        if (!Enabled) ms = 1;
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
