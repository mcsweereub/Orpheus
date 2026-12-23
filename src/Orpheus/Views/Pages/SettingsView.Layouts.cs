using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.Models;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

/// <summary>Settings, Dashboard: layouts saved under a name for one size of screen, each with a small picture.</summary>
public partial class SettingsView
{
    void ShowLayouts()
    {
        LayoutPanel.Children.Clear();
        var cards = new WrapPanel();
        foreach (var l in DashPanels.Layouts)
        {
            bool on = DashPanels.IsNow(l);
            var (screen, spots) = DashPanels.Look(l);
            bool classic = (l.Hero.GetValueOrDefault(screen == "x" ? "x" : "m") ?? "").StartsWith("classic");
            if (classic) spots.Remove("focus"); // part of the one panel
            var s = new StackPanel { Width = 176 };
            s.Children.Add(Picture(screen, spots, classic));
            var name = Ui.Text(l.Name, 13, "TextBrush", FontWeights.SemiBold);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.Margin = new Thickness(0, 8, 0, 2);
            s.Children.Add(name);
            s.Children.Add(Ui.Text((DashPanels.SideOf(l.Screen) == "x" ? "Ultrawide" : "Laptop") + (on ? ", in use" : ", click to use"), 12, "SubTextBrush"));
            var card = new Border { Child = s, Padding = new Thickness(10), CornerRadius = new CornerRadius(10) };
            card.SetResourceReference(Border.BackgroundProperty, "BgBrush");
            var use = new Button { Content = card, Padding = new Thickness(0), BorderThickness = new Thickness(on ? 2 : 1) };
            use.Styled("CardButton");
            if (on) use.SetResourceReference(BorderBrushProperty, "AccentBrush");
            AutomationProperties.SetName(use, $"Use layout {l.Name}{(on ? ", in use" : "")}");
            use.Click += (_, _) => { DashPanels.UseLayout(l.Id); ShowHeroes(); };

            var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            tools.Children.Add(Ui.IconButton("\uE8AC", $"Rename “{l.Name}”", () =>
            {
                if (HubDialog.Prompt(Window.GetWindow(this), "Rename layout", "A new name for this layout.", l.Name) is { } n && n.Trim() != l.Name) Tell(DashPanels.RenameLayout(l.Id, n));
            }));
            tools.Children.Add(Ui.IconButton("\uE74D", $"Delete “{l.Name}”", () =>
            {
                if (!HubDialog.Confirm(Window.GetWindow(this), "Delete layout", $"Delete “{l.Name}”? The dashboard itself doesn't change.", "Delete")) return;
                DashPanels.DeleteLayout(l.Id);
                Tell(null);
            }));
            var all = new StackPanel { Margin = new Thickness(0, 0, 12, 8) };
            all.Children.Add(use);
            all.Children.Add(tools);
            cards.Children.Add(all);
        }
        LayoutPanel.Children.Add(cards);
        var save = new Button { Content = "Save the current layout…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14) };
        save.Click += (_, _) =>
        {
            if (HubDialog.Prompt(Window.GetWindow(this), "Save the current layout", $"Keeps which panels are on the dashboard, where they are and how big, and how the Swarm is shown, for {(DashPanels.Side == "x" ? "an ultrawide" : "a laptop")} screen. The other size keeps its own.", "", "e.g. Work") is not { } n || n.Trim().Length == 0) return;
            if (DashPanels.FindLayout(n) is { } old && !HubDialog.Confirm(Window.GetWindow(this), "Replace layout", $"You already have “{old.Name}”. Replace it with the dashboard as it is now?", "Replace")) return;
            Tell(DashPanels.SaveLayoutAs(n));
        };
        LayoutPanel.Children.Add(save);
    }

    /// <summary>Shows the list again, here and on the dashboard; or what went wrong.</summary>
    void Tell(string? problem)
    {
        if (problem != null) HubDialog.Alert(Window.GetWindow(this), "Saved layouts", problem);
        DashPanels.Told();
        ShowLayouts();
    }
}
