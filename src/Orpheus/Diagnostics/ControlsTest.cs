#if DEBUG
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Orpheus.Controls;
using Orpheus.Helpers;
using Orpheus.Models;
using Orpheus.Services;

namespace Orpheus.Diagnostics;

public static partial class DevTools
{
    /// <summary>
    /// --capture &lt;dir&gt; --part controls: every control style in each of its states, in a dark and a light theme, with
    /// animations on and off (controls-*.png, menu-*.png, tooltip-*.png), and controls.txt, which samples the movements
    /// while they run. Hover can't be forced from code, so those columns set the template part the trigger would.
    /// </summary>
    static async Task ControlsTest(MainWindow w, string dir)
    {
        var log = new StringBuilder();
        var original = ConfigService.Current.Theme.Clone();
        try
        {
            foreach (var theme in new[] { "Graphite", "Paper" })
            {
                ConfigService.Current.Theme.CopyColorsFrom(ThemePresets.Find(theme)!);
                ThemeService.Apply(ConfigService.Current.Theme);
                // Real pages, to see the styles where they're used.
                foreach (var section in new[] { "Appearance", "Claude", "Notifications" })
                {
                    w.Navigate("Settings:" + section);
                    await Task.Delay(900);
                    Render(w, Path.Combine(dir, $"page-{section}-{theme}.png"));
                }
                foreach (var motion in new[] { true, false })
                {
                    Motion.Override = motion;
                    await ControlsShot(w, dir, $"{theme}-{(motion ? "motion" : "still")}", motion, log);
                }
            }
        }
        catch (Exception ex) { log.AppendLine("FAILED: " + ex); }
        Motion.Override = null;
        ConfigService.Current.Theme = original;
        ThemeService.Apply(original);
        File.WriteAllText(Path.Combine(dir, "controls.txt"), log.ToString());
    }

    static async Task ControlsShot(MainWindow w, string dir, string name, bool motion, StringBuilder log)
    {
        var rows = new StackPanel { Margin = new Thickness(24) };
        var toSet = new List<Action>();

        void Row(string label, params FrameworkElement[] items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 14) };
            var text = Ui.Text(label, 12, "FaintBrush");
            text.Width = 110;
            text.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(text);
            foreach (var item in items)
            {
                item.Margin = new Thickness(0, 0, 16, 0);
                item.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(item);
            }
            rows.Children.Add(row);
        }
        T Hover<T>(T c, string part = "Hover") where T : Control
        {
            toSet.Add(() => Motion.SetFadeTo((DependencyObject)c.Template.FindName(part, c), 1));
            return c;
        }
        T Pressed<T>(T b) where T : ButtonBase
        {
            // The real trigger: IsPressed has no public setter.
            toSet.Add(() => typeof(ButtonBase).GetProperty(nameof(ButtonBase.IsPressed))!.SetValue(b, true));
            return b;
        }
        Button B(string text, string? style = null)
        {
            var b = new Button { Content = text };
            return style == null ? b : b.Styled(style);
        }
        RadioButton Chip(string text, bool on = false) => new RadioButton { Content = text, IsChecked = on, GroupName = text + name, Margin = default }.Styled("ChipButton");
        CheckBox Switch(string text, bool on) => new() { Content = text, IsChecked = on };
        CheckBox Tick(string text, bool on) => new CheckBox { Content = text, IsChecked = on }.Styled("TickBox");
        TextBox Input(string text) => new() { Text = text, Width = 130 };
        ProgressBar Bar(double? value) => new ProgressBar { Width = 220, Maximum = 1, Value = value ?? 0, IsIndeterminate = value == null }.Styled("HubProgress");

        Row("Button", B("Rest"), Hover(B("Hover")), Pressed(Hover(B("Pressed"))), new Button { Content = "Disabled", IsEnabled = false }, B("Primary", "AccentButton"));
        Row("Pill", B("Rest", "PillButton"), Hover(B("Hover", "PillButton")), Pressed(Hover(B("Pressed", "PillButton"))));
        Row("Chip", Chip("Rest"), Hover(Chip("Hover")), Pressed(Hover(Chip("Pressed"))), Chip("Selected", true));
        Button Card(string text)
        {
            var b = B(text, "CardButton");
            b.Width = 130; b.Height = 64;
            return b;
        }
        Row("Card", Card("Rest"), Card("Hover"), Pressed(Card("Pressed")));
        Row("Tile", B("Rest", "TileButton"), Hover(B("Hover", "TileButton")), Pressed(Hover(B("Pressed", "TileButton"))));
        var probe = Switch("Off", false);
        Row("Switch", probe, Hover(Switch("Hover", false)), Switch("On", true), new CheckBox { Content = "Disabled", IsChecked = true, IsEnabled = false });
        Row("Tick box", Tick("Off", false), Tick("On", true), new CheckBox { Content = "Disabled off", IsEnabled = false }.Styled("TickBox"),
            new CheckBox { Content = "Disabled on", IsChecked = true, IsEnabled = false }.Styled("TickBox"));
        var focused = Input("Focused");
        Row("Text box", Input("Rest"), Hover(Input("Hover")), focused, new PasswordBox { Width = 130, Password = "secret" }, Hover(new PasswordBox { Width = 130, Password = "hover" }));
        var determinate = Bar(0.4);
        var busy = Bar(null);
        Row("Progress 40%", determinate);
        Row("Indeterminate", busy);
        var ring = new BusyRing();
        var big = new BusyRing { Width = 32, Height = 32 };
        var onAccent = new BusyRing();
        onAccent.SetResourceReference(BusyElement.FillProperty, "OnAccentBrush");
        var inButton = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { onAccent, new TextBlock { Text = "Saving", Margin = new Thickness(8, 0, 0, 0) } } } }.Styled("AccentButton");
        Row("Busy ring", ring, big, inButton);
        var tipFor = B("Has a tooltip");
        var menuFor = B("Has a menu");
        Row("Overlays", tipFor, menuFor);

        var window = new Window { Owner = w, Width = 800, SizeToContent = SizeToContent.Height, Content = rows, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        window.Style = (Style)Application.Current.FindResource("HubWindow");
        window.Show();
        await Task.Delay(500);
        foreach (var set in toSet) set();
        focused.Focus();
        await Task.Delay(500);
        Render(window, Path.Combine(dir, $"controls-{name}.png"));

        // The movements while they run: each sample should be part way when animations are on, and at the end when off.
        var knob = (FrameworkElement)probe.Template.FindName("Knob", probe);
        double Knob() => (knob.RenderTransform as TranslateTransform)?.X ?? 0;
        var segment = (BusyBar)busy.Template.FindName("Busy", busy);
        log.AppendLine($"== {name}: Windows animation effects really {(SystemParameters.ClientAreaAnimation ? "on" : "off")}, pretending {(motion ? "on" : "off")}");
        double angle = ring.Angle, offset = segment.Offset;
        probe.IsChecked = true;
        await Task.Delay(40);
        log.AppendLine($"switch knob after 40ms: {Knob():0.0} of 16");
        await Task.Delay(300);
        log.AppendLine($"switch knob after 340ms: {Knob():0.0}; ring turned {angle:0} -> {ring.Angle:0} degrees; progress segment moved {offset:0} -> {segment.Offset:0}; moving: ring {ring.IsMoving}, bar {segment.IsMoving}");

        var tip = new ToolTip { Content = "Rounded like the other small controls", PlacementTarget = tipFor, Placement = PlacementMode.Bottom };
        tip.IsOpen = true;
        await Task.Delay(40);
        var tipRoot = (FrameworkElement)VisualTreeHelper.GetChild(tip, 0);
        log.AppendLine($"tooltip opacity after 40ms: {tipRoot.Opacity:0.00}");
        await Task.Delay(400);
        RenderElement(tip, Path.Combine(dir, $"tooltip-{name}.png"));
        bool tipSeeThrough = SeeThrough(tipRoot);
        tip.IsOpen = false;

        var menu = new ContextMenu { PlacementTarget = menuFor, Placement = PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Chosen", IsChecked = true });
        menu.Items.Add(new MenuItem { Header = "Another" });
        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = "Disabled", IsEnabled = false });
        foreach (var opening in new[] { "first", "second" })
        {
            menu.IsOpen = true;
            await Task.Delay(40);
            var root = (FrameworkElement)VisualTreeHelper.GetChild(menu, 0);
            log.AppendLine($"menu {opening} opening, after 40ms: opacity {root.Opacity:0.00}, slide {(root.RenderTransform as TranslateTransform)?.Y ?? 0:0.0}px");
            await Task.Delay(400);
            if (opening == "first")
            {
                RenderElement(menu, Path.Combine(dir, $"menu-{name}.png"));
                log.AppendLine($"see-through round the corners: menu {SeeThrough(root)}, tooltip {tipSeeThrough}");
            }
            menu.IsOpen = false;
            await Task.Delay(300);
        }
        window.Close();
    }

    /// <summary>Whether a popup's window has per-pixel transparency; without it rounded corners show black.</summary>
    static bool SeeThrough(Visual v) => PresentationSource.FromVisual(v) is System.Windows.Interop.HwndSource { UsesPerPixelOpacity: true };
}
#endif
