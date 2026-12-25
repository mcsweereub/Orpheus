using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.Link;
using Orpheus.Services;
using Orpheus.Views.Dialogs;

namespace Orpheus.Views.Pages;

// Settings → Devices → Orpheus Link: pairing with another PC over Tailscale, which modules sync, sharing Ollama, and the transfer log.
// Built in code into LinkPanel.
public partial class SettingsView
{
    CheckBox _linkOn = null!, _linkShareOllama = null!, _linkShareJobs = null!;
    TextBlock _linkStatus = null!;
    TextBox _linkName = null!;
    Button _linkShowCode = null!, _linkEnterCode = null!;
    StackPanel _linkBody = null!, _linkPeers = null!, _linkModules = null!, _linkJobs = null!, _linkLog = null!, _linkNight = null!;
    Controls.ChoiceButton _linkOllamaFrom = null!;
    bool _linkRefreshQueued, _linkLogAll;

    static TextBlock SubHeading(string text)
    {
        var t = Ui.Text(text, 14, weight: FontWeights.SemiBold);
        t.Margin = new Thickness(0, 20, 0, 8);
        return t;
    }

    void BuildLink()
    {
        var p = LinkPanel;
        var intro = Hint("Links this PC with another of yours over Tailscale. Each module then opens with the latest copy of its data, whichever PC last used it. Data goes straight between the two PCs: nothing is stored online, and nothing listens on any other network.");
        intro.FontSize = 12.5;
        intro.Margin = new Thickness(0, 0, 0, 14);
        p.Children.Add(intro);

        _linkOn = new CheckBox { Content = "Link this PC with another of my PCs" };
        _linkOn.Click += (_, _) => LinkService.SetEnabled(_linkOn.IsChecked == true);
        p.Children.Add(_linkOn);
        _linkStatus = Hint("");
        _linkStatus.Margin = new Thickness(26, 0, 0, 10);
        p.Children.Add(_linkStatus);

        _linkBody = new StackPanel();
        p.Children.Add(_linkBody);

        _linkName = new TextBox { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        _linkName.LostFocus += (_, _) =>
        {
            var name = LinkNode.CleanName(_linkName.Text.Trim().Length == 0 ? Environment.MachineName : _linkName.Text);
            if (name != LinkService.Node.State.PcName) LinkService.Node.Update(s => s.PcName = name);
        };
        _linkBody.Children.Add(SettingRow("This PC's name", _linkName, 6));

        var pair = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        _linkShowCode = new Button { Content = "Pair another PC…", Margin = new Thickness(0, 0, 8, 8) };
        _linkShowCode.Click += async (_, _) => { if (LinkDialogs.ShowCode(Window.GetWindow(this)) is { } peer) await LinkDialogs.Review(Window.GetWindow(this), peer); };
        _linkEnterCode = new Button { Content = "Enter a code…", Margin = new Thickness(0, 0, 8, 8) };
        _linkEnterCode.Click += async (_, _) =>
        {
            _linkEnterCode.IsEnabled = false;
            try { if (await LinkDialogs.EnterCode(Window.GetWindow(this)) is { } peer) await LinkDialogs.Review(Window.GetWindow(this), peer); }
            finally { RefreshLink(); }
        };
        pair.Children.Add(_linkShowCode);
        pair.Children.Add(_linkEnterCode);
        _linkBody.Children.Add(pair);

        _linkPeers = new StackPanel();
        _linkBody.Children.Add(_linkPeers);

        _linkBody.Children.Add(SubHeading("Modules that sync"));
        _linkBody.Children.Add(Hint("Files that look like keys, passwords or tokens (.env, *.key, *.pem…) never leave this PC. Guardian and Privacy start off because their data is about the PC they're on. Night Shift shares its jobs instead (below)."));
        _linkModules = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        _linkBody.Children.Add(_linkModules);

        _linkBody.Children.Add(SubHeading("Night Shift jobs"));
        _linkShareJobs = new CheckBox { Content = "Share Night Shift's jobs with paired PCs" };
        _linkShareJobs.Click += (_, _) =>
        {
            LinkService.Node.Update(s => s.ShareJobs = _linkShareJobs.IsChecked == true);
            _ = LinkService.SyncJobs();
        };
        _linkBody.Children.Add(_linkShareJobs);
        _linkBody.Children.Add(Hint("Each PC shows what the other is running and has waiting, refreshed every minute. If the same job (same project and title) is on both, only one PC does it: the other moves its copy to Ideas and tells you. Titles and progress are shared, never prompts. It needs this switched on, and Orpheus open with Night Shift running in it, on both PCs."));
        _linkJobs = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        _linkBody.Children.Add(_linkJobs);

        _linkBody.Children.Add(SubHeading("Local models"));
        _linkShareOllama = new CheckBox { Content = "Share my local models (Ollama) with paired PCs" };
        _linkShareOllama.Click += (_, _) => LinkService.Node.Update(s => s.ShareOllama = _linkShareOllama.IsChecked == true);
        _linkBody.Children.Add(_linkShareOllama);
        _linkOllamaFrom = new Controls.ChoiceButton { Width = 240, HorizontalAlignment = HorizontalAlignment.Left };
        _linkOllamaFrom.Picked += v =>
        {
            LinkService.Node.Update(s => s.OllamaFrom = v);
            LocalAi.LocalModels.NotifyChanged();
            RefreshLocalAi();
        };
        _linkBody.Children.Add(SettingRow("Local AI uses models on", _linkOllamaFrom, 6));
        _linkBody.Children.Add(Hint("Choosing the other PC runs the models there, so your chats are sent to it over Tailscale. It has to be sharing its models, with Ollama running."));

        _linkNight = new StackPanel();
        _linkBody.Children.Add(_linkNight);

        _linkBody.Children.Add(SubHeading("Transfers"));
        _linkLog = new StackPanel();
        _linkBody.Children.Add(_linkLog);

        LinkService.Node.Changed += QueueLinkRefresh;
        LinkService.ListenerChanged += QueueLinkRefresh;
        LinkService.StatusChanged += _ => QueueLinkRefresh();
        LinkService.JobsChanged += QueueLinkRefresh;
    }

    void QueueLinkRefresh()
    {
        if (_linkRefreshQueued) return;
        _linkRefreshQueued = true;
        Dispatcher.BeginInvoke(() => { _linkRefreshQueued = false; if (IsVisible) RefreshLink(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    void RefreshLink()
    {
        var node = LinkService.Node;
        var s = node.State;
        _linkOn.IsChecked = s.Enabled;
        _linkBody.Visibility = s.Enabled ? Visibility.Visible : Visibility.Collapsed;
        _linkStatus.Text = !s.Enabled ? "Off. Nothing is listening." :
            LinkService.Problem is { } problem ? "⚠ " + problem :
            node.ListenAddress is { } ip ? $"On, at {ip} (Tailscale only)." : "Starting…";
        _linkStatus.SetResourceReference(TextBlock.ForegroundProperty, s.Enabled && LinkService.Problem != null ? "WarningBrush" : "SubTextBrush");
        if (!s.Enabled) return;
        if (!_linkName.IsKeyboardFocused) _linkName.Text = s.PcName;
        _linkShowCode.IsEnabled = _linkEnterCode.IsEnabled = node.Listening;
        _linkShareOllama.IsChecked = s.ShareOllama;
        _linkShareJobs.IsChecked = s.ShareJobs;
        _linkJobs.Children.Clear();
        foreach (var o in node.OtherJobs) _linkJobs.Children.Add(Ui.Text(LinkDialogs.JobsLine(o), 13));
        var peers = node.Peers;
        _linkOllamaFrom.SetOptions(peers.Select(x => (x.Name, x.Id)).Prepend(("This PC", "")), s.OllamaFrom);

        _linkPeers.Children.Clear();
        if (peers.Count == 0) _linkPeers.Children.Add(Hint("No paired PCs yet. Pair another PC shows a code here; Enter a code uses one shown on your other PC."));
        foreach (var peer in peers) _linkPeers.Children.Add(PeerRow(peer));

        _linkNight.Children.Clear();
        if (peers.Count > 0 && ConfigService.Current.Modules.Any(e => e.Id == "nightshift"))
        {
            _linkNight.Children.Add(Hint("Night Shift can run its local jobs on a paired PC too. In its Settings, under Other PCs, add that PC with this address and key. The key only opens the models there, never its data."));
            foreach (var peer in peers)
            {
                var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
                foreach (var (label, address) in new[] { ("Copy address", true), ("Copy key", false) })
                {
                    var b = new Button { Content = $"{label} for {peer.Name}", Margin = new Thickness(0, 0, 8, 6) };
                    b.Click += (_, _) =>
                    {
                        if (node.ForNightShift(peer) is not { } x) { HubDialog.Alert(Window.GetWindow(this), "Night Shift", $"The key for {peer.Name} can't be read. Pair the two PCs again."); return; }
                        try { Clipboard.SetText(address ? x.Address : x.Key); b.Content = "Copied"; }
                        catch (System.Runtime.InteropServices.COMException) { b.Content = "The clipboard is busy. Try again"; }
                    };
                    row.Children.Add(b);
                }
                _linkNight.Children.Add(row);
            }
        }

        _linkModules.Children.Clear();
        foreach (var e in ConfigService.Current.Modules.Where(m => LinkNode.CanSync(m.Id))) _linkModules.Children.Add(LinkModuleRow(e, peers));
        if (ConfigService.Current.Modules.Count == 0) _linkModules.Children.Add(Hint("No modules yet."));

        BuildLinkLog();
    }

    DockPanel PeerRow(LinkPeer peer)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(buttons, Dock.Right);
        var compare = new Button { Content = "Compare data…", ToolTip = "See which PC has the newer data for each module, and settle any that need a choice" };
        compare.Click += async (_, _) =>
        {
            compare.IsEnabled = false;
            await LinkDialogs.Review(Window.GetWindow(this), peer);
            compare.IsEnabled = true;
        };
        var remove = new Button { Content = "Remove", Margin = new Thickness(8, 0, 0, 0) };
        remove.Click += (_, _) =>
        {
            if (HubDialog.Confirm(Window.GetWindow(this), $"Remove {peer.Name}?", "It can't fetch anything from this PC any more. No data is deleted on either PC. Remove this PC from its list too.", "Remove"))
                LinkService.Node.RemovePeer(peer.Id);
        };
        buttons.Children.Add(compare);
        buttons.Children.Add(remove);
        row.Children.Add(buttons);
        var info = new StackPanel();
        info.Children.Add(Ui.Text(peer.Name, 14, weight: FontWeights.SemiBold));
        info.Children.Add(Ui.Text($"{peer.Address} · last seen {(peer.LastSeen is { } at ? LinkDialogs.When(at) : "never")}", 12, "SubTextBrush"));
        row.Children.Add(info);
        return row;
    }

    DockPanel LinkModuleRow(Models.ModuleEntry e, List<LinkPeer> peers)
    {
        var node = LinkService.Node;
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 2) };
        var backups = new Button { Content = "Backups…", VerticalAlignment = VerticalAlignment.Center, IsEnabled = node.Backups(e.Id).Count > 0, ToolTip = "Copies kept from before the link replaced this module's data" };
        backups.Click += async (_, _) => await LinkDialogs.Backups(Window.GetWindow(this), e);
        DockPanel.SetDock(backups, Dock.Right);
        row.Children.Add(backups);
        var box = new CheckBox { Content = e.Name, IsChecked = node.Syncs(e.Id), VerticalAlignment = VerticalAlignment.Center, Width = 220 };
        box.Click += (_, _) => node.Update(s => s.Sync[e.Id] = box.IsChecked == true);
        row.Children.Add(box);
        var status = LinkService.Status(e.Id) is { } o && node.Syncs(e.Id) ? LinkService.Describe(o) : ("", "", false);
        var text = Ui.Text(status.Item1, 12, "SubTextBrush");
        text.VerticalAlignment = VerticalAlignment.Center;
        if (status.Item2.Length > 0) text.ToolTip = status.Item2;
        row.Children.Add(text);
        return row;
    }

    void BuildLinkLog()
    {
        _linkLog.Children.Clear();
        var log = LinkService.Node.Log;
        if (log.Count == 0) { _linkLog.Children.Add(Hint("Nothing has been transferred yet.")); return; }
        foreach (var l in log.Take(_linkLogAll ? log.Count : 8))
        {
            var versions = l.What is "sent" or "failed" ? (l.ToVersion > 0 ? $"version {l.ToVersion}" : "") : $"version {l.FromVersion} → {l.ToVersion}";
            var what = l.What switch
            {
                "received" => $"↓ {l.Module} from {l.Pc}",
                "sent" => $"↑ {l.Module} to {l.Pc}",
                "kept" => $"{l.Module}: kept this PC's over {l.Pc}'s",
                "restored" => $"{l.Module}: backup restored",
                _ => $"⚠ {l.Module}: failed{(l.Pc.Length > 0 ? $" with {l.Pc}" : "")}",
            };
            var line = Ui.Text(string.Join("  ·  ", new[] { l.At.ToString("d MMM HH:mm"), what, l.Bytes > 0 ? LinkData.Size(l.Bytes) : "", versions, l.Note }.Where(x => x.Length > 0)), 12.5);
            line.Margin = new Thickness(0, 0, 0, 5);
            line.ToolTip = l.Note.Length > 0 ? l.Note : null;
            _linkLog.Children.Add(line);
        }
        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        if (log.Count > 8)
        {
            var more = new Button { Content = _linkLogAll ? "Show fewer" : $"Show all {log.Count}", Margin = new Thickness(0, 0, 8, 0) };
            more.Click += (_, _) => { _linkLogAll = !_linkLogAll; BuildLinkLog(); };
            buttons.Children.Add(more);
        }
        if (Directory.Exists(LinkService.Node.BackupRoot))
        {
            var open = new Button { Content = "Open link backups folder" };
            open.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { LinkService.Node.BackupRoot } })?.Dispose();
            buttons.Children.Add(open);
        }
        _linkLog.Children.Add(buttons);
    }
}
