using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Orpheus.Helpers;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

/// <summary>Settings, Dashboard: how the Swarm is shown on a laptop-shaped screen and on an ultrawide, with a small picture of each.</summary>
public partial class SettingsView
{
    void ShowHeroes()
    {
        ShowLayouts();
        HeroPanel.Children.Clear();
        foreach (var (screen, title) in new[] { ("m", "Normal screens"), ("x", "Ultrawide") })
        {
            var (style, side) = DashPanels.Hero(screen);
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
            var head = Ui.Text(title, 14, "TextBrush");
            head.Width = 190;
            head.Margin = new Thickness(0, 6, 0, 0);
            row.Children.Add(head);
            var right = new StackPanel();
            var styles = new WrapPanel();
            foreach (var (key, label, about) in DashPanels.HeroStyles)
            {
                bool on = key == style;
                var s = new StackPanel { Width = screen == "x" ? 176 : 150 };
                s.Children.Add(Picture(screen, key, side));
                var name = Ui.Text(label, 13, "TextBrush");
                name.FontWeight = FontWeights.SemiBold;
                name.Margin = new Thickness(0, 8, 0, 2);
                s.Children.Add(name);
                var small = Ui.Text(about, 12, "SubTextBrush");
                small.TextWrapping = TextWrapping.Wrap;
                s.Children.Add(small);
                var card = new Border { Child = s, Padding = new Thickness(10), CornerRadius = new CornerRadius(10) };
                card.SetResourceReference(Border.BackgroundProperty, "BgBrush");
                var b = new Button { Content = card, Padding = new Thickness(0), Margin = new Thickness(0, 0, 12, 10), BorderThickness = new Thickness(on ? 2 : 1), VerticalContentAlignment = VerticalAlignment.Top };
                AutomationProperties.SetName(b, $"{title}: {label}{(on ? ", selected" : "")}. {about}");
                b.Styled("CardButton");
                if (on) b.SetResourceReference(BorderBrushProperty, "AccentBrush");
                b.Click += (_, _) => Pick(screen, key, side, HeroPanel.Children.IndexOf(row), "style" + key);
                b.Tag = "style" + key;
                styles.Children.Add(b);
            }
            right.Children.Add(styles);
            var sides = new WrapPanel();
            foreach (var (key, label) in DashPanels.HeroSides)
            {
                var rb = new RadioButton { Content = label, GroupName = "Hero" + screen, IsChecked = key == side, MinWidth = 72, Tag = "side" + key };
                AutomationProperties.SetName(rb, $"{title}: Swarm {(key == "centre" ? "in the centre" : "on the " + key)}");
                rb.Styled("ChipButton");
                rb.Click += (_, _) => Pick(screen, style, key, HeroPanel.Children.IndexOf(row), "side" + key);
                sides.Children.Add(rb);
            }
            if (side == "own")
            {
                var own = Ui.Text("It's where you dragged it. Pick one to line it up again.", 12, "SubTextBrush");
                own.VerticalAlignment = VerticalAlignment.Center;
                own.Margin = new Thickness(4, 0, 0, 8);
                sides.Children.Add(own);
            }
            right.Children.Add(sides);
            row.Children.Add(right);
            HeroPanel.Children.Add(row);
        }
    }

    void Pick(string screen, string style, string side, int row, string focus)
    {
        DashPanels.SetHero(screen, style, side);
        ShowHeroes();
        // The buttons are new, so the keyboard goes back to the one just used.
        if (HeroPanel.Children[row] is DockPanel d && d.Children[1] is StackPanel s)
            s.Children.OfType<WrapPanel>().SelectMany(p => p.Children.OfType<Control>()).FirstOrDefault(c => (string?)c.Tag == focus)?.Focus();
    }

    /// <summary>The layout in miniature: the Swarm as a ball of dots, its card with the bright edge, the rest plain.</summary>
    static Canvas Picture(string screen, string style, string side) => Picture(screen, DashPanels.Plan(screen, style, side), style == "classic");

    static Canvas Picture(string screen, Dictionary<string, int[]> plan, bool classic)
    {
        if (plan.Count == 0) return new Canvas { Width = 150, Height = 92 };
        // A long narrow dashboard shows its top, like the screen does.
        int rows = plan.Values.Max(r => r[1] + r[3]);
        if (screen != "x") rows = Math.Min(rows, 24);
        double w = screen == "x" ? 176 : 150, h = screen == "x" ? 74 : 92, cw = (w + 3) / (screen == "x" ? 24 : 12), rh = (h + 3) / rows;
        var c = new Canvas { Width = w, Height = h };
        void Put(FrameworkElement e, double x, double y) { Canvas.SetLeft(e, x); Canvas.SetTop(e, y); c.Children.Add(e); }
        foreach (var (id, r) in plan)
        {
            if (r[1] >= rows) continue;
            double x = r[0] * cw, y = r[1] * rh, pw = Math.Max(1, r[2] * cw - 3), ph = Math.Max(1, Math.Min(r[3], rows - r[1]) * rh - 3);
            if (id != "hero" || classic)
            {
                var box = new Rectangle { Width = pw, Height = ph, RadiusX = 2.5, RadiusY = 2.5, StrokeThickness = id == "focus" ? 1.5 : 1 };
                box.SetResourceReference(Shape.FillProperty, "SurfaceBrush");
                box.SetResourceReference(Shape.StrokeProperty, id == "focus" ? "Accent3Brush" : "LineBrush");
                Put(box, x, y);
            }
            if (id != "hero") continue;
            double size = Math.Min(pw * (classic ? 0.42 : 0.7), ph * 0.72), bx = x + pw * (classic ? 0.25 : 0.5) - size / 2, by = y + (ph - size) / 2;
            var ball = new Ellipse { Width = size, Height = size, StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 0.6, 1.1 } };
            ball.SetResourceReference(Shape.StrokeProperty, "Accent2Brush");
            Put(ball, bx, by);
            var core = new Ellipse { Width = size * 0.5, Height = size * 0.5 };
            core.SetResourceReference(Shape.FillProperty, "AccentBrush");
            Put(core, bx + size * 0.25, by + size * 0.25);
            if (classic)
                for (int i = 0; i < 3; i++)
                {
                    var line = new Rectangle { Width = pw * (i == 2 ? 0.25 : 0.4), Height = 3, RadiusX = 1.5, RadiusY = 1.5 };
                    line.SetResourceReference(Shape.FillProperty, i == 0 ? "TextBrush" : "LineStrongBrush");
                    Put(line, x + pw * 0.5, y + ph / 2 - 9 + i * 7);
                }
        }
        return c;
    }

    void OpenDashboard_Click(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.Navigate("Dashboard");
}
