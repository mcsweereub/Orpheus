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

// Settings → module health, notifications, Claude usage, idle stop and backups.
public partial class SettingsView
{
    // ---------------- module health ----------------

    /// <summary>Orpheus's own warnings (moved out of the sidebar), or a line saying all is well.</summary>
    void BuildAppStatus()
    {
        AppStatusList.Children.Clear();
        void Row(string brush, string icon, string text)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            var g = Ui.Glyph(icon, 14, brush);
            g.Margin = new Thickness(0, 2, 12, 0);
            g.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(g, Dock.Left);
            row.Children.Add(g);
            var t = Ui.Text(text, 14);
            t.TextWrapping = TextWrapping.Wrap;
            t.TextTrimming = TextTrimming.None;
            row.Children.Add(t);
            AppStatusList.Children.Add(row);
        }
        bool any = false;
        if (ConfigService.Current.HotkeyEnabled && MainWindow.HotkeyInUse)
        {
            any = true;
            Row("WarningBrush", "\uE7BA", "Ctrl+Alt+H is in use by another app, so it can't bring Orpheus to the front. Close that app (or change its shortcut) and restart Orpheus.");
        }
        if (MainWindow.IsAdmin)
        {
            any = true;
            Row("WarningBrush", "\uE7BA", "Orpheus is running as administrator, so every app you launch from it will too. Start it normally unless you need that.");
        }
        if (!any)
            Row("SuccessBrush", "\uE73E", ConfigService.Current.HotkeyEnabled
                ? "Orpheus is fine. Ctrl+Alt+H brings it to the front from anywhere."
                : "Orpheus is fine.");
    }

    void BuildHealth()
    {
        HealthList.Children.Clear();
        var hosts = ModuleManager.All;
        if (hosts.Count == 0) { HealthList.Children.Add(Ui.Text("No modules yet.", 13, "SubTextBrush")); }
        foreach (var h in hosts)
        {
            var stats = ModuleStats.For(h.Entry.Id);
            var week = stats.Where(s => s.At > DateTime.Now.AddDays(-7)).ToList();
            var fails = week.Where(s => !s.Ok).ToList();
            var retried = week.Count(s => s.Ok && s.Retried);
            var typical = ModuleStats.TypicalSeconds(h.Entry.Id);
            var last = stats.LastOrDefault();

            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(buttons, Dock.Right);
            var host = h;
            var log = new Button { Content = "Log", Margin = new Thickness(8, 0, 0, 0), IsEnabled = File.Exists(h.LogPath) };
            log.Click += (_, _) => Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { host.LogPath } });
            var action = new Button { Margin = new Thickness(8, 0, 0, 0), IsEnabled = h.State != ModuleState.Starting };
            action.Content = h.State == ModuleState.Running ? "Restart" : "Start";
            action.Click += async (_, _) =>
            {
                action.IsEnabled = false;
                if (host.State == ModuleState.Running) await host.RestartAsync(m => ModuleManager.Approve(Window.GetWindow(this), m, changed: true));
                else await ModuleManager.StartAsync(host, Window.GetWindow(this));
                BuildHealth();
            };
            buttons.Children.Add(action);
            buttons.Children.Add(log);
            row.Children.Add(buttons);

            var dot = WidgetKit.Dot(h.State switch
            {
                ModuleState.Running => WidgetKit.Up,
                ModuleState.Starting => WidgetKit.Amber,
                ModuleState.Failed => WidgetKit.Down,
                _ => WidgetKit.Grey,
            });
            dot.VerticalAlignment = VerticalAlignment.Top;
            dot.Margin = new Thickness(0, 6, 10, 0);
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);

            var info = new StackPanel();
            string state = h.State switch
            {
                ModuleState.Running => $"Running · {(h.MemoryMb() is { } mb ? MemoryWatch.Gb(mb) : "?")} memory · up {Since(h)}",
                ModuleState.Starting => "Starting…",
                ModuleState.Failed => "Not running (the last start failed)",
                _ => "Stopped",
            };
            info.Children.Add(Ui.Text($"{h.Entry.Name}  ·  {state}", 13.5, weight: FontWeights.SemiBold));
            var parts = new List<string>();
            parts.Add(typical is { } t ? $"usually ready in {t:0.#} s" : "no successful start recorded yet");
            if (last != null) parts.Add($"last start {last.At:ddd HH:mm} ({(last.Ok ? $"{last.Seconds:0.#} s" : "failed")})");
            parts.Add(fails.Count == 0 ? "no failures this week" : $"{fails.Count} failed start{(fails.Count == 1 ? "" : "s")} this week");
            if (retried > 0) parts.Add($"{retried} needed a second try");
            var detail = Ui.Text(string.Join(" · ", parts), 12, "SubTextBrush");
            detail.TextWrapping = TextWrapping.Wrap;
            info.Children.Add(detail);
            if (fails.LastOrDefault() is { } f)
            {
                var why = Ui.Text($"Last failure ({f.At:ddd HH:mm}): {f.Reason}", 12, "SubTextBrush");
                why.TextWrapping = TextWrapping.Wrap;
                why.TextTrimming = TextTrimming.None;
                info.Children.Add(why);
            }
            row.Children.Add(info);
            HealthList.Children.Add(row);
        }
        HealthMemory.Text = MemoryWatch.Now() is { } mem
            ? $"This PC: {MemoryWatch.Gb(mem.FreeMb)} memory free of {MemoryWatch.Gb(mem.TotalMb)}" +
              (mem.FreeMb < MemoryWatch.LowMb ? ". That's low, which slows module starts: close some apps or stop modules you aren't using." : ".")
            : "";
    }

    static string Since(ModuleHost h)
    {
        var last = ModuleStats.For(h.Entry.Id).LastOrDefault(s => s.Ok);
        if (last == null) return "?";
        var d = DateTime.Now - last.At;
        return d.TotalMinutes < 60 ? $"{(int)d.TotalMinutes} min" : d.TotalHours < 48 ? $"{(int)d.TotalHours} h" : $"{(int)d.TotalDays} days";
    }

    // ---------------- notifications ----------------

    void BuildNotifications()
    {
        var n = ConfigService.Current.Notifications;
        PopupsBox.IsChecked = n.WindowsPopups;
        PopupModules.Children.Clear();
        foreach (var m in ConfigService.Current.Modules)
        {
            var id = m.Id;
            var cb = new CheckBox { Content = m.Name, IsChecked = !n.QuietModules.Contains(id), Margin = new Thickness(0, 0, 18, 4), IsEnabled = n.WindowsPopups };
            cb.Click += (_, _) =>
            {
                if (cb.IsChecked == true) n.QuietModules.Remove(id); else if (!n.QuietModules.Contains(id)) n.QuietModules.Add(id);
                ConfigService.Save();
            };
            PopupModules.Children.Add(cb);
        }
        if (ConfigService.Current.Modules.Count == 0) PopupModules.Children.Add(Ui.Text("No modules yet.", 12, "SubTextBrush"));
    }

    void PopupsBox_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Current.Notifications.WindowsPopups = PopupsBox.IsChecked == true;
        ConfigService.Save();
        BuildNotifications();
    }

    // ---------------- Claude usage ----------------

    void UsageRefresh_Click(object sender, RoutedEventArgs e) => RefreshUsage();

    async void RefreshUsage()
    {
        UsageGrid.Children.Clear();
        UsageGrid.RowDefinitions.Clear();
        UsageGrid.ColumnDefinitions.Clear();
        UsageGrid.Children.Add(Ui.Text("Reading…", 12, "SubTextBrush"));
        List<Claude.ClaudeUsage.Row> rows;
        try { rows = await Task.Run(Claude.ClaudeUsage.Read); }
        catch (Exception ex) { UsageGrid.Children.Clear(); UsageGrid.Children.Add(Ui.Text("Couldn't read usage: " + ex.Message, 12, "SubTextBrush")); return; }

        UsageGrid.Children.Clear();
        foreach (var w in new[] { new GridLength(1, GridUnitType.Star), new GridLength(110), new GridLength(110), new GridLength(110) })
            UsageGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        void Cell(int r, int c, string text, string brush = "TextBrush", FontWeight? weight = null, string? tip = null)
        {
            var t = Ui.Text(text, 12.5, brush, weight);
            t.Margin = new Thickness(0, 3, 8, 3);
            t.ToolTip = tip;
            if (c > 0) t.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetRow(t, r);
            Grid.SetColumn(t, c);
            UsageGrid.Children.Add(t);
        }
        static string Fmt(Claude.ClaudeUsage.Totals t) => t.Calls == 0 ? "–"
            : Claude.ClaudeUsage.Tokens(t.AllTokens) + (t.CostUsd is { } c ? $" · ${c:0.00}" : "");
        static string Tip(Claude.ClaudeUsage.Totals t) => t.Calls == 0 ? "Nothing used"
            : $"{t.Calls} replies · {Claude.ClaudeUsage.Tokens(t.Input)} in · {Claude.ClaudeUsage.Tokens(t.Output)} out · " +
              $"{Claude.ClaudeUsage.Tokens(t.CacheRead)} read from cache · {Claude.ClaudeUsage.Tokens(t.CacheWrite)} written to cache";

        UsageGrid.RowDefinitions.Add(new RowDefinition());
        Cell(0, 0, "", "SubTextBrush");
        Cell(0, 1, "Last 5 hours", "SubTextBrush", FontWeights.SemiBold);
        Cell(0, 2, "Today", "SubTextBrush", FontWeights.SemiBold);
        Cell(0, 3, "Last 7 days", "SubTextBrush", FontWeights.SemiBold);
        int i = 1;
        foreach (var r in rows)
        {
            UsageGrid.RowDefinitions.Add(new RowDefinition());
            Cell(i, 0, r.Source, tip: r.Note);
            Cell(i, 1, Fmt(r.FiveHours), tip: Tip(r.FiveHours));
            Cell(i, 2, Fmt(r.Today), tip: Tip(r.Today));
            Cell(i, 3, Fmt(r.Week), tip: Tip(r.Week));
            i++;
        }
        UsageGrid.RowDefinitions.Add(new RowDefinition());
        var note = Ui.Text("Hover a number for the breakdown. Modules appear once they've used Claude since this update (Finigan and The Informant report it).", 11.5, "SubTextBrush");
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(note, i);
        Grid.SetColumnSpan(note, 4);
        UsageGrid.Children.Add(note);
    }

    // ---------------- idle stop and backups ----------------

    void BuildIdleAndBackupChoices()
    {
        foreach (var (label, minutes) in new[] { ("Never", 0), ("15 min", 15), ("30 min", 30), ("1 hour", 60), ("2 hours", 120) })
        {
            var rb = new RadioButton { Content = label, GroupName = "IdleStop", Tag = minutes, MinWidth = 44 };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                ConfigService.Current.ModuleIdleStopMinutes = minutes;
                ConfigService.Save();
            };
            IdlePanel.Children.Add(rb);
        }
        foreach (var (key, label, _) in BackupService.Frequencies)
        {
            var rb = new RadioButton { Content = label, GroupName = "BackupFreq", Tag = key, MinWidth = 44 };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                ConfigService.Current.Backup.Frequency = key;
                ConfigService.Save();
                RefreshBackup();
            };
            BackupFrequencyPanel.Children.Add(rb);
        }
        foreach (var n in new[] { 3, 7, 14, 30 })
        {
            var rb = new RadioButton { Content = $"Last {n}", GroupName = "BackupKeep", Tag = n, MinWidth = 44 };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                ConfigService.Current.Backup.Keep = n;
                ConfigService.Save();
            };
            BackupKeepPanel.Children.Add(rb);
        }
    }

    void RefreshBackup()
    {
        var b = ConfigService.Current.Backup;
        bool was = _loading;
        _loading = true;
        foreach (RadioButton rb in BackupFrequencyPanel.Children) rb.IsChecked = (string)rb.Tag == b.Frequency;
        foreach (RadioButton rb in BackupKeepPanel.Children) rb.IsChecked = (int)rb.Tag == b.Keep;
        foreach (RadioButton rb in IdlePanel.Children) rb.IsChecked = (int)rb.Tag == ConfigService.Current.ModuleIdleStopMinutes;
        _loading = was;
        BackupModulesBox.IsChecked = b.IncludeModuleData;
        BackupFolderText.Text = BackupService.Folder;
        BackupFolderText.ToolTip = BackupService.Folder;
        BackupFolderReset.Visibility = string.IsNullOrWhiteSpace(b.Folder) ? Visibility.Collapsed : Visibility.Visible;
        bool apart = !string.IsNullOrWhiteSpace(b.OlderFolder);
        BackupOlderText.Text = apart ? b.OlderFolder : "They stay in the same folder";
        BackupOlderText.ToolTip = apart ? $"Only the newest backup stays in {BackupService.Folder}" : null;
        BackupOlderReset.Visibility = apart ? Visibility.Visible : Visibility.Collapsed;
        BackupSyncWarning.Visibility = BackupService.IsCloudSynced(BackupService.Folder) ? Visibility.Visible : Visibility.Collapsed;
        BackupNowButton.IsEnabled = !BackupService.Running;
        BackupNowButton.Content = BackupService.Running ? "Backing up…" : "Back up now";
        var parts = new List<string>();
        parts.Add(b.LastBackup is { } last ? $"Last backup: {last:ddd d MMM, HH:mm}." : "No automatic backup yet.");
        if (b.LastError != null) parts.Add($"The last try failed: {b.LastError}");
        parts.Add(BackupService.NextDue is { } next ? (next <= DateTime.Now ? "Next: within a few minutes." : $"Next: {next:ddd d MMM, HH:mm}.") : "Automatic backups are off.");
        BackupStatus.Text = string.Join(" ", parts);
    }

    void BackupModulesBox_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Current.Backup.IncludeModuleData = BackupModulesBox.IsChecked == true;
        ConfigService.Save();
    }

    void BackupFolder_Click(object sender, RoutedEventArgs e) =>
        ChooseBackupFolder("Where to keep Orpheus backups", BackupService.Folder, f => ConfigService.Current.Backup.Folder = f);

    void BackupOlder_Click(object sender, RoutedEventArgs e) =>
        ChooseBackupFolder("Where to move older Orpheus backups", BackupService.OlderFolder, f => ConfigService.Current.Backup.OlderFolder = f);

    void BackupOlderReset_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Current.Backup.OlderFolder = "";
        ConfigService.Save();
        RefreshBackup();
    }

    void ChooseBackupFolder(string title, string now, Action<string> set)
    {
        var dlg = new OpenFolderDialog { Title = title };
        if (Directory.Exists(now)) dlg.InitialDirectory = now;
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        if (PathSafety.IsRemote(dlg.FolderName)
            && !HubDialog.Confirm(Window.GetWindow(this), "Back up to a network folder?",
                "Backups can include your module data (finances, habits). Only use a network folder you trust.", "Use it"))
            return;
        set(dlg.FolderName);
        ConfigService.Save();
        RefreshBackup();
    }

    void BackupFolderReset_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Current.Backup.Folder = "";
        ConfigService.Save();
        RefreshBackup();
    }

    async void BackupNow_Click(object sender, RoutedEventArgs e)
    {
        var path = await BackupService.RunAsync();
        if (path == null && ConfigService.Current.Backup.LastError is { } err)
            HubDialog.Alert(Window.GetWindow(this), "Backup failed", err);
        RefreshBackup();
    }

    void OpenBackups_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(BackupService.Folder);
        Process.Start("explorer.exe", $"\"{BackupService.Folder}\"");
    }
}
