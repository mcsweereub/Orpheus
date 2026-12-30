using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Orpheus.Controls;
using Orpheus.Helpers;
using Xunit;

namespace Orpheus.Tests;

/// <summary>
/// The control styles: every one loads and applies its template, and they move (or don't) as docs/design-language.md
/// says. No theme is loaded, so the theme's brushes are simply missing.
/// </summary>
public class StyleTests
{
    [Fact]
    public void Every_style_applies_its_template() => Sta(styles =>
    {
        var applied = new List<string>();
        foreach (DictionaryEntry entry in styles)
        {
            var key = entry.Key.ToString()!;
            // FocusRing is a style with no target type, only ever used as a focus visual.
            var type = entry.Value switch
            {
                Style s => key == "FocusRing" ? typeof(Button) : s.TargetType,
                ControlTemplate t => t.TargetType,
                _ => null,
            };
            if (type == null) continue;
            var control = (FrameworkElement)Activator.CreateInstance(type == typeof(Control) ? typeof(Button) : type)!;
            control.Resources = styles;
            if (key == "FocusRing") ((Control)control).Template = (ControlTemplate)((Setter)((Style)entry.Value!).Setters[0]).Value;
            else if (entry.Value is Style style) control.Style = style;
            else ((Control)control).Template = (ControlTemplate)entry.Value!;
            if (control is Window) continue; // only setters, no template

            Layout(control);
            // The states whose triggers name parts of the template.
            if (control is ToggleButton toggle) { toggle.IsChecked = true; toggle.IsChecked = false; }
            if (control is ProgressBar bar) bar.IsIndeterminate = true;
            control.IsEnabled = false;
            Layout(control);
            if (control is Control) Assert.True(VisualTreeHelper.GetChildrenCount(control) > 0 || control is ItemsControl, key + " drew nothing");
            applied.Add(key);
        }
        // Guards against the loop quietly skipping things.
        foreach (var name in new[] { "AccentButton", "TileButton", "CardButton", "PillButton", "ChipButton", "TickBox", "NavButton", "HubProgress", "VScroll", "BareTextBox" })
            Assert.Contains(name, applied);
        Assert.True(applied.Count >= 30, "only applied " + applied.Count);
    });

    [Fact]
    public void Styles_leave_movement_to_Motion() => Sta(styles =>
    {
        // A Storyboard in a template would ignore Windows' "Animation effects" setting.
        foreach (var value in styles.Values)
        {
            var triggers = value switch
            {
                Style s => s.Triggers.Concat((s.Setters.OfType<Setter>().Select(x => x.Value).OfType<ControlTemplate>().FirstOrDefault()?.Triggers) ?? Enumerable.Empty<TriggerBase>()),
                ControlTemplate t => t.Triggers,
                _ => Enumerable.Empty<TriggerBase>(),
            };
            Assert.All(triggers, t => Assert.Empty(t.EnterActions.Concat(t.ExitActions)));
        }
        Assert.Equal(PopupAnimation.None, styles[SystemParameters.MenuPopupAnimationKey]);
        Assert.Equal(PopupAnimation.None, styles[SystemParameters.ToolTipPopupAnimationKey]);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Switch_knob_slides_and_jumps_when_animations_are_off(bool motion) => Sta(styles =>
    {
        Motion.Override = motion;
        var box = new CheckBox { Style = (Style)styles[typeof(CheckBox)] };
        using var window = new OffScreen(styles, box);
        var knob = Part(box, "Knob");

        box.IsChecked = true;
        var move = Assert.IsType<TranslateTransform>(knob.RenderTransform);
        Assert.Equal(16, (double)move.GetAnimationBaseValue(TranslateTransform.XProperty));
        Assert.Equal(motion, move.HasAnimatedProperties);
        Assert.Equal(motion, Part(box, "On").HasAnimatedProperties);
        Assert.Equal(1, (double)Part(box, "On").GetAnimationBaseValue(UIElement.OpacityProperty));
    });

    [Theory]
    [InlineData(true, 0.97)]
    [InlineData(false, 1.0)]
    public void Scaling_only_happens_when_animations_are_on(bool motion, double expected) => Sta(styles =>
    {
        Motion.Override = motion;
        var part = new Border();
        using var window = new OffScreen(styles, part);
        Motion.SetScaleTo(part, 0.97);
        var scale = Assert.IsType<ScaleTransform>(part.RenderTransform);
        Assert.Equal(expected, (double)scale.GetAnimationBaseValue(ScaleTransform.ScaleXProperty));
        Assert.Equal(motion, scale.HasAnimatedProperties);
    });

    [Fact]
    public void Ticks_and_chips_show_their_state_from_the_start() => Sta(styles =>
    {
        Motion.Override = true;
        var tick = new CheckBox { Style = (Style)styles["TickBox"], IsChecked = true };
        var chip = new RadioButton { Style = (Style)styles["ChipButton"], IsChecked = true };
        var panel = new StackPanel();
        panel.Children.Add(tick);
        panel.Children.Add(chip);
        using var window = new OffScreen(styles, panel);
        Assert.Equal(1, Part(tick, "Tick").Opacity);
        Assert.Equal(1, Part(chip, "Selected").Opacity);
        Assert.Equal(0, Part(chip, "Hover").Opacity);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Indeterminate_progress_is_never_a_full_bar(bool motion) => Sta(styles =>
    {
        Motion.Override = motion;
        var bar = new ProgressBar { Style = (Style)styles["HubProgress"], Width = 200, Maximum = 1, IsIndeterminate = true };
        using var window = new OffScreen(styles, bar);
        var busy = (BusyBar)Part(bar, "Busy");
        Assert.NotEqual(Visibility.Visible, Part(bar, "PART_Indicator").Visibility);
        Assert.True(busy.IsVisible);
        Assert.Equal(motion, busy.IsMoving);
        Assert.Equal(motion ? Visibility.Visible : Visibility.Hidden, busy.Child.Visibility);
        Assert.Equal(60, busy.Child.RenderSize.Width, 1.0);

        // Windows' setting changing while it's on screen.
        Motion.Override = !motion;
        Assert.Equal(!motion, busy.IsMoving);

        bar.IsIndeterminate = false;
        bar.Value = 0.25;
        window.Pump();
        Assert.Equal(Visibility.Visible, Part(bar, "PART_Indicator").Visibility);
        Assert.Equal(50, Part(bar, "PART_Indicator").ActualWidth, 1.0);
        Assert.False(busy.IsMoving);
    });

    [Fact]
    public void Busy_ring_has_a_name_and_stops_off_screen() => Sta(styles =>
    {
        Motion.Override = true;
        var ring = new BusyRing();
        using var window = new OffScreen(styles, ring);
        Assert.True(ring.IsMoving);
        var peer = UIElementAutomationPeer.CreatePeerForElement(ring);
        Assert.Equal("Busy", peer.GetName());
        Assert.Equal(AutomationControlType.ProgressBar, peer.GetAutomationControlType());
        AutomationProperties.SetName(ring, "Downloading the model");
        Assert.Equal("Downloading the model", peer.GetName());

        ring.Visibility = Visibility.Collapsed;
        window.Pump();
        Assert.False(ring.IsMoving);
    });

    static FrameworkElement Part(Control c, string name) => (FrameworkElement)c.Template.FindName(name, c);

    static void Layout(FrameworkElement e)
    {
        e.ApplyTemplate();
        e.Measure(new Size(400, 100));
        e.Arrange(new Rect(0, 0, 400, 100));
        e.UpdateLayout();
    }

    /// <summary>A real window far off the screen, so things count as visible.</summary>
    sealed class OffScreen : IDisposable
    {
        readonly Window _window;

        public OffScreen(ResourceDictionary styles, UIElement content)
        {
            _window = new Window
            {
                Resources = styles, Content = new StackPanel { Children = { content } }, Width = 300, Height = 200,
                Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
            };
            _window.Show();
            Pump();
        }

        public void Pump()
        {
            _window.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }

        public void Dispose() => _window.Close();
    }

    static readonly object OneAtATime = new();

    /// <summary>WPF needs a single-threaded apartment. Motion.Override is shared, so one test at a time.</summary>
    static void Sta(Action<ResourceDictionary> test)
    {
        lock (OneAtATime)
        {
            Exception? error = null;
            var t = new Thread(() =>
            {
                try { test((ResourceDictionary)Application.LoadComponent(new Uri("/Orpheus;component/Themes/Styles.xaml", UriKind.Relative))); }
                catch (Exception ex) { error = ex; }
                finally
                {
                    Motion.Override = null;
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            t.Join();
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }
    }
}
