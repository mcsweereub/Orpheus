using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Orpheus.Helpers;
using Orpheus.Interop;
using Orpheus.Models;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Widgets;

namespace Orpheus.Views.Pages;

// Settings → hub modules.
public partial class SettingsView
{
    // ---------------- hub modules ----------------

    void BuildModulesList()
    {
        ModulesList.Children.Clear();
        var hosts = ModuleManager.All;
        if (hosts.Count == 0)
        {
            var none = Ui.Text("No modules yet.", 13.5, "SubTextBrush");
            none.Margin = new Thickness(0, 0, 0, 8);
            ModulesList.Children.Add(none);
            return;
        }

        var byUse = new CheckBox
        {
            Content = "Order the sidebar by how often I use each module",
            ToolTip = "Recent use counts more. It's sorted again each time Orpheus starts.",
            IsChecked = ConfigService.Current.ModulesByUse,
            Margin = new Thickness(0, 0, 0, 14),
        };
        byUse.Click += (_, _) => ModuleManager.SetOrderByUse(byUse.IsChecked == true);
        ModulesList.Children.Add(byUse);
        bool manual = !ConfigService.Current.ModulesByUse;

        for (int index = 0; index < hosts.Count; index++)
        {
            var host = hosts[index];
            var entry = host.Entry;
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };

            // Order: the sidebar lists modules in this order.
            var order = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var up = Ui.IconButton("", $"Move {entry.Name} up", () => ModuleManager.Move(entry, -1));
            var down = Ui.IconButton("", $"Move {entry.Name} down", () => ModuleManager.Move(entry, +1));
            up.IsEnabled = index > 0;
            down.IsEnabled = index < hosts.Count - 1;
            if (hosts.Count > 1 && manual) { order.Children.Add(up); order.Children.Add(down); }
            else order.Width = hosts.Count > 1 ? 28 : 0; // keep rows lined up
            DockPanel.SetDock(order, Dock.Left);
            row.Children.Add(order);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(buttons, Dock.Right);
            var open = new Button { Content = "Open", Margin = new Thickness(8, 0, 0, 0) };
            open.Click += (_, _) => (Application.Current.MainWindow as MainWindow)?.Navigate("module:" + entry.Id);
            var log = new Button { Content = "Log", Margin = new Thickness(8, 0, 0, 0), IsEnabled = File.Exists(host.LogPath) };
            log.Click += (_, _) => Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { host.LogPath } });
            var remove = new Button { Content = "Remove", Margin = new Thickness(8, 0, 0, 0) };
            remove.Click += (_, _) =>
            {
                if (HubDialog.Confirm(Window.GetWindow(this), $"Remove {entry.Name}?",
                        "Orpheus stops its backend and forgets it. The project folder isn't touched.", "Remove"))
                    ModuleManager.Remove(entry);
            };
            buttons.Children.Add(open);
            buttons.Children.Add(log);
            buttons.Children.Add(remove);
            row.Children.Add(buttons);

            var info = new StackPanel();
            var name = Ui.Text(entry.Name, 14, weight: FontWeights.SemiBold);
            info.Children.Add(name);
            var folder = Ui.Text(entry.Folder, 12, "SubTextBrush");
            info.Children.Add(folder);
            var auto = new CheckBox { Content = "Start when Orpheus opens", IsChecked = entry.AutoStart, Margin = new Thickness(0, 8, 0, 0) };
            auto.Click += (_, _) => { entry.AutoStart = auto.IsChecked == true; ConfigService.Save(); };
            info.Children.Add(auto);
            row.Children.Add(info);
            ModulesList.Children.Add(row);
        }
    }

    void AddModule_Click(object sender, RoutedEventArgs e)
    {
        if (ModuleManager.AddInteractive(Window.GetWindow(this)) is { } entry)
            (Application.Current.MainWindow as MainWindow)?.Navigate("module:" + entry.Id);
    }
}
