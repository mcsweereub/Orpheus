using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Orpheus.Helpers;

namespace Orpheus.Controls;

/// <summary>
/// "Working, no idea how long": one part that keeps moving while it's on screen. With animation effects off it draws a
/// still, broken shape instead, which can't be mistaken for a finished one. Movement is a transform only, one loop per
/// <c>DurationLoop</c>.
/// </summary>
public abstract class BusyElement : Decorator
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush),
        typeof(BusyElement), new FrameworkPropertyMetadata(null, (d, _) => ((BusyElement)d).Repaint()));

    /// <summary>The colour of the moving part (the accent unless set).</summary>
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }

    bool _listening;

    /// <summary>Whether the moving part is moving now.</summary>
    public bool IsMoving { get; private set; }

    protected BusyElement()
    {
        SetResourceReference(FillProperty, "AccentBrush");
        IsVisibleChanged += (_, _) => { Listen(IsVisible); Update(); };
        SizeChanged += (_, _) => Update();
    }

    void Listen(bool on)
    {
        if (on == _listening) return;
        _listening = on;
        if (on) Motion.EnabledChanged += Update;
        else Motion.EnabledChanged -= Update;
    }

    /// <summary>Starts or stops the movement to match what's on screen and Windows' setting.</summary>
    void Update()
    {
        var time = TryFindResource("DurationLoop") is Duration d ? d : (Duration?)null;
        IsMoving = IsVisible && Motion.Enabled && time != null && ActualWidth > 0;
        Child.Visibility = IsMoving ? Visibility.Visible : Visibility.Hidden;
        Animate(IsMoving ? time : null);
        InvalidateVisual();
    }

    protected virtual void Repaint() => InvalidateVisual();

    /// <summary>Loops the moving part, or stops it when <paramref name="loop"/> is null.</summary>
    protected abstract void Animate(Duration? loop);

    protected static DoubleAnimation Loop(double from, double to, Duration time) =>
        new(from, to, time) { RepeatBehavior = RepeatBehavior.Forever };
}

/// <summary>A segment that travels along a progress bar's track (HubProgress when IsIndeterminate).</summary>
public sealed class BusyBar : BusyElement
{
    const double Share = 0.3, Radius = 3;
    readonly Border _segment = new() { CornerRadius = new CornerRadius(Radius) };
    readonly TranslateTransform _move = new();

    public BusyBar()
    {
        ClipToBounds = true;
        _segment.RenderTransform = _move;
        _segment.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding(nameof(Fill)) { Source = this });
        Child = _segment;
    }

    /// <summary>How far the segment is from the left edge now.</summary>
    internal double Offset => _move.X;

    protected override Size MeasureOverride(Size constraint) => default;

    protected override Size ArrangeOverride(Size size)
    {
        _segment.Arrange(new Rect(0, 0, size.Width * Share, size.Height));
        return size;
    }

    protected override void Animate(Duration? loop) => _move.BeginAnimation(TranslateTransform.XProperty,
        loop is { } time ? Loop(-ActualWidth * Share, ActualWidth, time) : null);

    protected override void OnRender(DrawingContext dc)
    {
        if (IsMoving || Fill == null) return;
        // Still: evenly spaced dashes across the whole track, so it reads as neither empty, part-done nor full.
        int count = Math.Max(3, (int)(ActualWidth / 24));
        double step = ActualWidth / count;
        for (int i = 0; i < count; i++)
            dc.DrawRoundedRectangle(Fill, null, new Rect(i * step + step / 4, 0, step / 2, ActualHeight), Radius, Radius);
    }
}

/// <summary>
/// A small spinning ring for "working" beside text or inside a button: 16px unless sized. Give it an accessible name
/// that says what is busy (AutomationProperties.Name), and set <see cref="BusyElement.Fill"/> to OnAccentBrush on an
/// accent button.
/// </summary>
public sealed class BusyRing : BusyElement
{
    const double Thickness = 2;
    readonly Arc _arc = new();

    public BusyRing()
    {
        Width = Height = 16;
        VerticalAlignment = VerticalAlignment.Center;
        _arc.RenderTransformOrigin = new Point(0.5, 0.5);
        _arc.RenderTransform = new RotateTransform();
        Child = _arc;
        AutomationProperties.SetName(this, "Busy");
    }

    /// <summary>How far round the arc is now, in degrees.</summary>
    internal double Angle => ((RotateTransform)_arc.RenderTransform).Angle;

    protected override void Repaint()
    {
        _arc.Stroke = Fill;
        _arc.InvalidateVisual();
        InvalidateVisual();
    }

    protected override void Animate(Duration? loop) => _arc.RenderTransform.BeginAnimation(RotateTransform.AngleProperty,
        loop is { } time ? Loop(0, 360, time) : null);

    protected override void OnRender(DrawingContext dc)
    {
        if (IsMoving || Fill == null) return;
        // Still: a dashed circle, so it can't pass for a finished one.
        var pen = new Pen(Fill, Thickness) { DashStyle = new DashStyle([1.6, 1.6], 0) };
        double r = (Math.Min(ActualWidth, ActualHeight) - Thickness) / 2;
        dc.DrawEllipse(null, pen, new Point(ActualWidth / 2, ActualHeight / 2), r, r);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(BusyRing ring) : FrameworkElementAutomationPeer(ring)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ProgressBar;
        protected override string GetClassNameCore() => nameof(BusyRing);
        protected override bool IsContentElementCore() => true;
        protected override bool IsControlElementCore() => true;
    }

    /// <summary>Three quarters of a circle.</summary>
    sealed class Arc : FrameworkElement
    {
        public Brush? Stroke;

        protected override void OnRender(DrawingContext dc)
        {
            double r = (Math.Min(ActualWidth, ActualHeight) - Thickness) / 2;
            if (r <= 0 || Stroke == null) return;
            var c = new Point(ActualWidth / 2, ActualHeight / 2);
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(new Point(c.X, c.Y - r), false, false);
                ctx.ArcTo(new Point(c.X - r, c.Y), new Size(r, r), 0, true, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, new Pen(Stroke, Thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, g);
        }
    }
}
