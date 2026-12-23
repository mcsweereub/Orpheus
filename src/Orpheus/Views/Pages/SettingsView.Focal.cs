using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Orpheus.Helpers;
using Orpheus.Interop;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

/// <summary>Settings, Colours: the focal colour. Suggestions, a slider over the hues the rule allows, or any colour, moved to fit.</summary>
public partial class SettingsView
{
    readonly WrapPanel _focalIdeas = new() { Margin = new Thickness(0, 0, 0, 8) };
    readonly Slider _focalHue = new() { Minimum = 0, SmallChange = 1, LargeChange = 10 };
    readonly Border _focalStrip = new() { Height = 12, CornerRadius = new CornerRadius(6), Margin = new Thickness(8, 0, 8, 0) };
    readonly TextBox _focalHex = new() { Width = 110 };
    readonly TextBlock _focalNote = Ui.Text("", 12, "SubTextBrush");
    readonly DispatcherTimer _focalSoon = new() { Interval = TimeSpan.FromMilliseconds(60) };

    static Color Now(string brush) => ThemeService.Brush(brush) is SolidColorBrush b ? b.Color : Colors.Gray;
    static bool LightNow => Application.Current.Resources["IsLightTheme"] is true;

    void BuildFocal()
    {
        FocalPanel.Children.Add(_focalIdeas);

        DockPanel Row(string label, UIElement content)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var l = Ui.Text(label, 14);
            l.Width = 190;
            l.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(l);
            row.Children.Add(content);
            FocalPanel.Children.Add(row);
            return row;
        }

        var hue = new StackPanel { MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, Width = 420 };
        hue.Children.Add(_focalStrip);
        hue.Children.Add(_focalHue);
        AutomationProperties.SetName(_focalHue, "Focal colour hue");
        Row("Pick a hue", hue);
        _focalHue.ValueChanged += (_, _) => { if (!_loading) { _focalSoon.Stop(); _focalSoon.Start(); } }; // a drag repaints the whole app, so not for every pixel
        _focalSoon.Tick += (_, _) =>
        {
            _focalSoon.Stop();
            SetFocal(ChartColors.FocalAt((ChartColors.FocalArc(Now("AccentBrush"), Now("Accent2Brush")).From + _focalHue.Value) % 360, Now("BgBrush"), LightNow));
        };

        var own = new StackPanel { Orientation = Orientation.Horizontal };
        own.Children.Add(_focalHex);
        AutomationProperties.SetName(_focalHex, "Focal colour hex code");
        var pick = new Button { Content = "Colour picker…", Margin = new Thickness(10, 0, 0, 0) };
        pick.Click += (_, _) => { if (ColorPicker.Pick(Window.GetWindow(this), Now("Accent3Brush")) is { } c) SetFocal(c); };
        own.Children.Add(pick);
        Row("Or your own", own);
        _focalHex.LostKeyboardFocus += (_, _) => TypedFocal();
        _focalHex.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) TypedFocal(); };

        _focalNote.TextWrapping = TextWrapping.Wrap;
        _focalNote.Margin = new Thickness(0, 0, 0, 12);
        AutomationProperties.SetLiveSetting(_focalNote, AutomationLiveSetting.Polite);
        FocalPanel.Children.Add(_focalNote);

        // What it looks like in use.
        var head = Ui.Text("This is what you see first", 22, "Accent3Brush", FontWeights.Bold);
        head.SetResourceReference(TextBlock.FontFamilyProperty, "HeadingFont");
        head.VerticalAlignment = VerticalAlignment.Center;
        var go = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(20, 0, 0, 0), Child = Ui.Text("Review", 14, "BgBrush", FontWeights.SemiBold) };
        go.SetResourceReference(Border.BackgroundProperty, "Accent3Brush");
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(head);
        line.Children.Add(go);
        var card = new Border { Child = line, Padding = new Thickness(18, 14, 18, 14), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left };
        card.SetResourceReference(Border.BackgroundProperty, "BgBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "Accent3Brush");
        FocalPanel.Children.Add(card);
    }

    void TypedFocal()
    {
        var typed = _focalHex.Text.Trim();
        if (typed.Length == 0) { if (T.Accent3 != null) SetFocal(null); else ShowFocal(); return; }
        if (!ThemeService.TryParseColor(typed, out var c)) { ShowFocal(); _focalNote.Text = $"“{typed}” isn't a colour code. Try something like #4CECF0."; return; }
        if (ThemeService.ToHex(c) != ThemeService.ToHex(Now("Accent3Brush"))) SetFocal(c);
    }

    /// <summary>Uses this colour (null = let Orpheus choose), moved to fit the rule if it has to be, and says so.</summary>
    void SetFocal(Color? want)
    {
        var fit = want is { } w ? ChartColors.Focal(w, Now("AccentBrush"), Now("Accent2Brush"), Now("BgBrush"), LightNow) : (Color?)null;
        bool allowed = want is { } a && ChartColors.FocalAllowed(a, Now("AccentBrush"), Now("Accent2Brush"));
        SetColor("Accent3", want is { } g && ChartColors.Grey(g) ? null : fit is { } f ? ThemeService.ToHex(f) : null);
        ShowFocal();
        if (want is not { } c || fit is not { } got || ThemeService.ToHex(got) == ThemeService.ToHex(c)) return;
        _focalNote.Text = ChartColors.Grey(c) ? "Greys don't stand out from the text, so Orpheus chose a colour instead."
            : !allowed ? $"{ThemeService.ToHex(c)} is too close to your accent, so it moved to the nearest hue that stands out: {ThemeService.ToHex(got)}."
            : $"{ThemeService.ToHex(c)} was hard to read on this background, so it's now {ThemeService.ToHex(got)}.";
    }

    void ShowFocal()
    {
        bool was = _loading;
        _loading = true;
        Color accent = Now("AccentBrush"), accent2 = Now("Accent2Brush"), bg = Now("BgBrush"), now = Now("Accent3Brush");
        var arc = ChartColors.FocalArc(accent, accent2);

        int focused = _focalIdeas.Children.OfType<UIElement>().ToList().FindIndex(x => x.IsKeyboardFocused);
        _focalIdeas.Children.Clear();
        void Add(Color c, string name, bool on, Action use, string? text = null)
        {
            var dot = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Background = new SolidColorBrush(c) };
            var s = new StackPanel { Orientation = Orientation.Horizontal };
            s.Children.Add(dot);
            var t = Ui.Text(text ?? name, 13, "TextBrush");
            t.Margin = new Thickness(8, 0, 4, 0);
            t.VerticalAlignment = VerticalAlignment.Center;
            s.Children.Add(t);
            var b = new Button { Content = s, Padding = new Thickness(6, 4, 8, 4), Margin = new Thickness(0, 0, 8, 8), BorderThickness = new Thickness(on ? 2 : 1), ToolTip = ThemeService.ToHex(c) };
            if (on) b.SetResourceReference(BorderBrushProperty, "TextBrush");
            AutomationProperties.SetName(b, $"Focal colour: {name}{(on ? ", selected" : "")}");
            b.Click += (_, _) => use();
            _focalIdeas.Children.Add(b);
        }
        Add(ChartColors.Focal(null, accent, accent2, bg, LightNow), "Auto", T.Accent3 == null, () => SetFocal(null));
        var used = new HashSet<string>();
        foreach (var c in ChartColors.FocalIdeas(accent, accent2, bg, LightNow))
        {
            var name = ChartColors.HueName(c);
            Add(c, used.Add(name) ? name : name + " 2", T.Accent3 != null && c == now, () => SetFocal(c));
        }
        if (focused >= 0 && focused < _focalIdeas.Children.Count) _focalIdeas.Children[focused].Focus();

        var strip = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        for (int i = 0; i <= 12; i++) strip.GradientStops.Add(new GradientStop(ChartColors.FocalAt((arc.From + arc.Width * i / 12) % 360, bg, LightNow), i / 12.0));
        _focalStrip.Background = strip;
        _focalHue.Maximum = arc.Width;
        if (!_focalSoon.IsEnabled) _focalHue.Value = Math.Clamp(ChartColors.FocalPlace(now, accent, accent2), 0, arc.Width);
        _focalHex.Text = ThemeService.ToHex(now);
        _focalNote.Text = T.Accent3 == null ? "Auto: straight across the wheel from your two accents." : "";
        _loading = was;
    }

#if DEBUG
    /// <summary>Checks: picks a focal colour the way typing one does. Returns what's shown and what it says.</summary>
    internal (string Colour, string Note) TestFocal(string hex) { _focalHex.Text = hex; TypedFocal(); return (ThemeService.ToHex(Now("Accent3Brush")), _focalNote.Text); }
    internal string TestFocalClick(int i) { ((Button)_focalIdeas.Children[i]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); return ThemeService.ToHex(Now("Accent3Brush")); }
    internal async Task<string> TestFocalSlide(double part) { _focalHue.Value = _focalHue.Maximum * part; await Task.Delay(200); return ThemeService.ToHex(Now("Accent3Brush")); }
    internal FrameworkElement TestFocalPanel => FocalPanel;
#endif
}
