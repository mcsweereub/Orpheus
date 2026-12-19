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

// Settings → Claude.
public partial class SettingsView
{
    // ---------------- Claude ----------------

    void RefreshClaude()
    {
        var c = ConfigService.Current.Claude;
        var exe = Claude.ClaudeCode.FindExe();
        bool custom = !string.IsNullOrWhiteSpace(c.ExePath);
        ClaudeExeStatus.Text = exe == null
            ? "Not found. Install Claude Code or choose claude.exe."
            : (custom ? "Chosen: " : "Found: ") + exe;
        ClaudeExeStatus.ToolTip = exe;
        ClaudeExeReset.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        ClaudeFolderStatus.Text = Claude.ClaudeCode.WorkingFolder + "  (changes apply to new chats)";
        ClaudeContinueBox.IsChecked = c.ContinueLast;
        BuildModelPickers();
    }

    void BuildModelPickers()
    {
        ChatModelHost.Content = new Claude.ModelPicker(() => Claude.ClaudeModels.Chat, Claude.ClaudeModels.SetChat, () => "Claude Code default");
        ModuleModelsList.Children.Clear();
        foreach (var m in ConfigService.Current.Modules)
        {
            var id = m.Id;
            var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            var picker = new Claude.ModelPicker(() => Claude.ClaudeModels.ForModule(id) ?? "", v => Claude.ClaudeModels.SetModule(id, v),
                () => "Same as chat / its own setting");
            DockPanel.SetDock(picker, Dock.Right);
            row.Children.Add(picker);
            row.Children.Add(new TextBlock { Text = m.Name, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });
            ModuleModelsList.Children.Add(row);
        }
        if (ConfigService.Current.Modules.Count == 0)
            ModuleModelsList.Children.Add(new TextBlock { Text = "No modules added yet.", FontSize = 12, Opacity = 0.7 });
    }

    void ClaudeExe_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Choose the Claude Code program", Filter = "Claude Code (claude.exe; claude.cmd)|claude.exe;claude.cmd|Programs|*.exe;*.cmd" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        ConfigService.Current.Claude.ExePath = dlg.FileName;
        ConfigService.Save();
        RefreshClaude();
    }

    void ClaudeExeReset_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Current.Claude.ExePath = "";
        ConfigService.Save();
        RefreshClaude();
    }

    void ClaudeFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "Folder Claude Code works in", InitialDirectory = Claude.ClaudeCode.WorkingFolder };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        ConfigService.Current.Claude.WorkingFolder = dlg.FolderName;
        ConfigService.Save();
        RefreshClaude();
    }

    void ClaudeContinueBox_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Current.Claude.ContinueLast = ClaudeContinueBox.IsChecked == true;
        ConfigService.Save();
    }
}
