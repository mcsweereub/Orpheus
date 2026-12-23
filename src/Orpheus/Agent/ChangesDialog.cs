using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Orpheus.Helpers;

namespace Orpheus.Agent;

/// <summary>"What Claude changed": everything it did through Orpheus's tools, each with Undo or Put back.</summary>
static class ChangesDialog
{
    public static void Show(Window? owner)
    {
        var said = Ui.Text("", 13, "AccentBrush");
        said.TextWrapping = TextWrapping.Wrap;
        said.TextTrimming = TextTrimming.None;
        said.Margin = new Thickness(0, 12, 0, 0);
        said.Visibility = Visibility.Collapsed;
        AutomationProperties.SetLiveSetting(said, AutomationLiveSetting.Polite);
        var list = new StackPanel();
        var body = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        body.Children.Add(said);

        void Draw()
        {
            list.Children.Clear();
            string day = "";
            foreach (var c in AgentJournal.All.Reverse())
            {
                var d = c.At.Date == DateTime.Today ? "Today" : c.At.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : c.At.ToString("dddd d MMMM");
                if (d != day)
                {
                    var h = Ui.Text(day = d, 12, "SubTextBrush", FontWeights.SemiBold);
                    h.Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 14, 0, 4);
                    list.Children.Add(h);
                }
                list.Children.Add(Row(c));
            }
            if (list.Children.Count == 0) list.Children.Add(Ui.Text("Nothing yet. When Claude changes a note, a to-do, a panel, a light or a module, it's listed here.", 13.5, "SubTextBrush").Wrapped());
        }

        DockPanel Row(AgentChange c)
        {
            var row = new DockPanel { Margin = new Thickness(0, 3, 10, 3) };
            var b = new Button { Content = c.Undone ? "Put back" : "Undo", MinWidth = 86, IsEnabled = c.Can, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
            AutomationProperties.SetName(b, $"{b.Content}: {c.What}");
            b.Click += async (_, _) =>
            {
                b.IsEnabled = false;
                var (_, text) = await AgentJournal.Flip(c.Id, Window.GetWindow(list));
                said.Text = text;
                said.Visibility = Visibility.Visible;
                Draw();
            };
            DockPanel.SetDock(b, Dock.Right);
            row.Children.Add(b);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            words.Children.Add(Ui.Text(c.What, 13.5, c.Undone ? "SubTextBrush" : "TextBrush").Wrapped());
            words.Children.Add(Ui.Text($"{c.At:HH:mm}{(c.Undone ? ", undone" : "")}{(c.Can ? "" : ". Can't be undone: " + c.Stuck)}", 11.5, "SubTextBrush").Wrapped());
            row.Children.Add(words);
            return row;
        }

        void Refresh() => list.Dispatcher.BeginInvoke(Draw);
        Draw();
        AgentJournal.Changed += Refresh;
        try { HubDialog.Show(owner, "What Claude changed", "Undo any of it, in any order. Anything you've changed yourself since is kept. Changes are remembered for 30 days on this PC.", body, 620); }
        finally { AgentJournal.Changed -= Refresh; }
    }

    static TextBlock Wrapped(this TextBlock t)
    {
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        return t;
    }
}
