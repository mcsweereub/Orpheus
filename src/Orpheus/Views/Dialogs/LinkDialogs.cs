using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Orpheus.Controls;
using Orpheus.Helpers;
using Orpheus.Link;
using Orpheus.Models;

namespace Orpheus.Views.Dialogs;

/// <summary>The link's dialogs: pairing (both ends), choosing a copy, the first-sync review, and a module's backups.</summary>
public static class LinkDialogs
{
    static TextBlock Wrapped(string text, double size = 13, string brush = "SubTextBrush", double top = 0)
    {
        var t = Ui.Text(text, size, brush);
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.Margin = new Thickness(0, top, 0, 0);
        return t;
    }

    public static string When(DateTime utc) => utc == default ? "" : utc.ToLocalTime().ToString("d MMM yyyy, HH:mm");

    /// <summary>The other PC's Night Shift in one line.</summary>
    public static string JobsLine(PeerJobs p)
    {
        if (p.Problem.Length > 0) return $"{p.Pc}: {p.Problem}{(p.At is { } at ? $" Last seen {When(at)}." : "")}";
        var running = p.Jobs.Where(j => j.Status == "running").Select(j => j.Title).ToList();
        int waiting = p.Jobs.Count(j => j.Status != "running" && j.Status != "done");
        return $"{p.Pc}: {(running.Count == 0 ? "nothing running" : "running " + string.Join(", ", running))} · {waiting} waiting";
    }

    static string About(CopyInfo c) =>
        c.Version == 0 ? "no data" :
        c.Running && c.Files == 0 ? "open now" :
        $"{LinkData.Size(c.Bytes)}, {When(c.Modified)}";

    /// <summary>Says why Orpheus is still open while it closes. Not modal: the caller closes it.</summary>
    public static Window Sending(Window owner, Action closeNow)
    {
        var names = string.Join(" and ", LinkService.Node.Peers.Select(p => p.Name));
        var panel = new StackPanel { Margin = new Thickness(26, 22, 26, 22) };
        panel.Children.Add(Ui.Text("Closing Orpheus", 18, weight: FontWeights.SemiBold));
        panel.Children.Add(Wrapped($"Sending your latest changes to {names}, so it has them with this PC off. A few seconds at most.", 13.5, top: 8));
        var now = new Button { Content = "Close now", MinWidth = 90, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        now.Click += (_, _) => closeNow();
        panel.Children.Add(now);
        var w = new Window
        {
            Title = "Closing Orpheus", Width = 440, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, Content = panel,
            WindowStartupLocation = owner.WindowState == WindowState.Minimized ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (owner.WindowState != WindowState.Minimized) w.Owner = owner;
        w.SetResourceReference(FrameworkElement.StyleProperty, "HubWindow");
        Services.ThemeService.Attach(w);
        w.Closed += (_, _) => closeNow();
        w.Show();
        return w;
    }

    /// <summary>Shows a one-time code and waits for the other PC to use it. Returns the PC that did, or null.</summary>
    public static LinkPeer? ShowCode(Window? owner)
    {
        var node = LinkService.Node;
        var code = node.NewCode();
        LinkPeer? paired = null;
        var panel = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        var big = Ui.Text($"{code[..3]} {code[3..]}", 40, weight: FontWeights.SemiBold);
        big.FontFamily = new FontFamily(ThemePresets.MonoFont);
        big.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(big);
        var status = Wrapped($"Waiting for the other PC. This PC's address is {node.ListenAddress}. The code works once, for 10 minutes.", top: 14);
        status.TextAlignment = TextAlignment.Center;
        panel.Children.Add(status);
        void OnPaired(LinkPeer p) => panel.Dispatcher.BeginInvoke(() =>
        {
            paired = p;
            big.Text = "Paired";
            status.Text = $"✓ Paired with {p.Name}.";
        });
        node.Paired += OnPaired;
        try { HubDialog.Show(owner, "Pair another PC", "On your other PC, open Orpheus → Settings → Devices, switch it on, and choose Enter a code.", panel, 480); }
        finally { node.Paired -= OnPaired; node.CancelCode(); }
        return paired;
    }

    /// <summary>Asks for the other PC and its code, and pairs. Returns the paired PC, or null if cancelled.</summary>
    public static async Task<LinkPeer?> EnterCode(Window? owner)
    {
        var pcs = await Tailscale.OtherPcs();
        var address = new TextBox { Tag = "Tailscale address, e.g. 100.101.102.103" };
        var codeBox = new TextBox { Tag = "6-digit code", Margin = new Thickness(0, 10, 0, 0) };
        var panel = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        if (pcs.Count > 0)
        {
            var choice = new ChoiceButton("Choose a PC") { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 10) };
            var first = pcs.OrderByDescending(p => p.Online).First();
            choice.SetOptions(pcs.Select(p => ($"{p.Name}{(p.Online ? "" : "  (offline)")}", p.Address)), first.Address);
            address.Text = first.Address;
            choice.Picked += v => address.Text = v;
            panel.Children.Add(choice);
        }
        panel.Children.Add(address);
        panel.Children.Add(codeBox);
        while (HubDialog.Form(owner, "Enter a code", "On your other PC, open Orpheus → Settings → Devices and choose Pair another PC. It shows a code.", panel, "Pair", () =>
                   address.Text.Trim().Length == 0 ? "Choose the other PC, or type its Tailscale address." :
                   Digits(codeBox.Text).Length != 6 ? "The code is 6 digits." : null))
        {
            ((Panel)panel.Parent).Children.Remove(panel); // so it can be shown again after a mistake
            try { return await LinkService.Node.PairWith(address.Text, LinkNode.DefaultPort, Digits(codeBox.Text)); }
            catch (IOException ex) { HubDialog.Alert(owner, "Not paired", ex.Message); }
        }
        return null;
    }

    static string Digits(string s) => string.Concat(s.Where(char.IsAsciiDigit));

    /// <summary>Which copy to use when both sides changed (or have never matched). Closing it means "decide later".</summary>
    public static LinkChoice Choose(Window? owner, string module, LinkOutcome o)
    {
        var pc = o.Peer!.Name;
        bool first = o.Compare == LinkCompare.FirstSync;
        var later = new RadioButton { Content = "Decide later (use this PC's for now)", GroupName = "LinkChoice", IsChecked = true };
        var ours = new RadioButton { Content = $"Keep this PC's   ({About(o.Ours!)})", GroupName = "LinkChoice", IsEnabled = o.Ours!.Version > 0 };
        var theirs = new RadioButton { Content = $"Take {pc}'s   ({About(o.Theirs!)})", GroupName = "LinkChoice", IsEnabled = o.Theirs!.Version > 0 };
        var panel = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
        foreach (var r in new[] { later, ours, theirs })
        {
            r.Styled("ChipButton");
            r.HorizontalAlignment = HorizontalAlignment.Stretch;
            panel.Children.Add(r);
        }
        panel.Children.Add(Wrapped("The copy you don't choose stays in the link's backups (Settings → Devices).", 12, top: 14));
        bool ok = HubDialog.Form(owner, first ? $"First sync: {module}" : $"{module} changed on both PCs",
            first ? $"This PC and {pc} haven't synced {module} before. Which data should both use?"
                  : $"{module} was changed here and on {pc} since they last matched. The two can't be merged, so choose which data both should use.",
            panel, "Continue");
        return !ok || later.IsChecked == true ? LinkChoice.Later : ours.IsChecked == true ? LinkChoice.KeepOurs : LinkChoice.TakeTheirs;
    }

    /// <summary>Fetches both sides and shows the review: what would happen to each module, changed or skipped before anything runs.</summary>
    public static async Task Review(Window? owner, LinkPeer peer)
    {
        List<(LinkModule Module, CopyInfo Ours, CopyInfo Theirs, LinkCompare Compare)> rows;
        List<string> onlyThere;
        try { (rows, onlyThere) = await LinkService.Node.Review(peer); }
        catch (IOException ex) { HubDialog.Alert(owner, "Can't compare yet", ex.Message); return; }
        var choices = ShowReview(owner, peer, rows, onlyThere);
        if (choices.Count == 0) return;
        var lines = new List<string>();
        foreach (var (m, choice) in choices)
        {
            var r = await LinkService.Resolve(peer, m.Id, choice, owner);
            lines.Add(r.Kind == LinkOutcomeKind.Failed ? $"⚠ {m.Name}: {r.Detail}" :
                choice == LinkChoice.TakeTheirs ? $"✓ {m.Name}: now {peer.Name}'s data" : $"✓ {m.Name}: this PC's data kept; {peer.Name} takes it when it opens the module");
        }
        HubDialog.Alert(owner, "Sync finished", string.Join("\n", lines));
    }

    public static List<(LinkModule Module, LinkChoice Choice)> ShowReview(Window? owner, LinkPeer peer,
        List<(LinkModule Module, CopyInfo Ours, CopyInfo Theirs, LinkCompare Compare)> rows, List<string> onlyThere)
    {
        var picks = new List<(LinkModule, ChoiceButton)>();
        var grid = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        foreach (var w in new[] { 1.1, 1.5, 1.5 }) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        void Cell(FrameworkElement e, int col)
        {
            Grid.SetRow(e, grid.RowDefinitions.Count - 1);
            Grid.SetColumn(e, col);
            e.VerticalAlignment = VerticalAlignment.Center;
            if (e is TextBlock) e.Margin = new Thickness(0, 6, 12, 6);
            grid.Children.Add(e);
        }
        void Row() => grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 40 });

        Row();
        Cell(Ui.Text("Module", 12, "FaintBrush"), 0);
        Cell(Ui.Text("This PC", 12, "FaintBrush"), 1);
        Cell(Ui.Text(peer.Name, 12, "FaintBrush"), 2);
        Cell(Ui.Text("What to do", 12, "FaintBrush"), 3);
        foreach (var (m, ours, theirs, compare) in rows.Where(r => r.Ours.Version > 0 || r.Theirs.Version > 0))
        {
            Row();
            Cell(Ui.Text(m.Name, 14, weight: FontWeights.SemiBold), 0);
            bool weAreNewer = ours.Version > 0 && (theirs.Version == 0 || ours.Modified >= theirs.Modified);
            bool tell = compare != LinkCompare.Same && !m.Running && !theirs.Running && ours.Version > 0 && theirs.Version > 0;
            Cell(Wrapped(About(ours) + (tell && weAreNewer ? " (newer)" : ""), 13, ours.Version == 0 ? "FaintBrush" : "TextBrush"), 1);
            Cell(Wrapped(About(theirs) + (tell && !weAreNewer ? " (newer)" : ""), 13, theirs.Version == 0 ? "FaintBrush" : "TextBrush"), 2);
            if (compare == LinkCompare.Same) { Cell(Ui.Text("Already the same", 13, "SubTextBrush"), 3); continue; }
            if (m.Running || theirs.Running) { Cell(Wrapped(m.Running ? "Open here: stop it first" : $"Open on {peer.Name}: stop it there first"), 3); continue; }
            if (compare == LinkCompare.TheirsNewer) { Cell(Wrapped("Fetched when you open it"), 3); continue; }
            if (compare == LinkCompare.OursNewer) { Cell(Wrapped($"{peer.Name} fetches it when opened there"), 3); continue; }
            var pick = new ChoiceButton { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 4) };
            var options = new List<(string, string)> { ("Skip for now", nameof(LinkChoice.Later)) };
            if (ours.Version > 0) options.Add(("Use this PC's on both", nameof(LinkChoice.KeepOurs)));
            if (theirs.Version > 0) options.Add(($"Use {peer.Name}'s on both", nameof(LinkChoice.TakeTheirs)));
            // Only a first sync gets a suggestion; when both sides changed, that's yours to call.
            pick.SetOptions(options, (compare == LinkCompare.FirstSync ? LinkNode.Suggest(ours, theirs) : LinkChoice.Later).ToString());
            Cell(pick, 3);
            picks.Add((m, pick));
        }
        var panel = new StackPanel();
        panel.Children.Add(new ScrollViewer { Content = grid, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (grid.RowDefinitions.Count == 1) panel.Children.Add(Wrapped("Neither PC has data for a module that syncs on both.", top: 8));
        if (onlyThere.Count > 0) panel.Children.Add(Wrapped($"{peer.Name} also has {string.Join(", ", onlyThere)}, not added to Orpheus on this PC. Add {(onlyThere.Count == 1 ? "it" : "them")} here to sync.", 12.5, top: 12));
        panel.Children.Add(Wrapped("“Skip for now” is preselected where the newer copy is much smaller, because that's often an almost empty database from opening the module once. Replaced copies go to the link's backups.", 12, top: 12));

        var title = $"Sync with {peer.Name}";
        const string message = "Nothing has been copied yet. Check each module, then apply.";
        if (picks.Count == 0) { HubDialog.Show(owner, title, "Nothing needs a decision.", panel, 820); return []; }
        if (!HubDialog.Form(owner, title, message, panel, "Apply", width: 820)) return [];
        return picks.Select(p => (p.Item1, Enum.Parse<LinkChoice>(p.Item2.Value))).Where(p => p.Item2 != LinkChoice.Later).ToList();
    }

    /// <summary>A module's link backups, to put one back.</summary>
    public static async Task Backups(Window? owner, ModuleEntry module)
    {
        var node = LinkService.Node;
        var files = node.Backups(module.Id);
        if (files.Count == 0) { HubDialog.Alert(owner, "No backups yet", $"The link backs up {module.Name}'s data here each time it's about to replace it, and keeps the last {LinkData.KeepBackups}."); return; }
        var pick = new ChoiceButton { HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 16, 0, 0) };
        pick.SetOptions(files.Select(f => ($"{Label(f.Name)}  ·  {LinkData.Size(f.Length)}", f.FullName)), files[0].FullName);
        if (!HubDialog.Form(owner, $"Restore {module.Name}'s data", "The current data is backed up first. The restored copy then counts as the newest, so your other PC takes it too.", pick, "Restore")) return;
        var host = Modules.ModuleManager.Find(module.Id);
        if (host?.State is Modules.ModuleState.Running or Modules.ModuleState.Starting) host.Stop("Stopped to restore a backup of its data.");
        try
        {
            await node.RestoreBackup(module.Id, pick.Value);
            HubDialog.Alert(owner, "Restored", $"{module.Name} uses the restored data the next time you open it.");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { HubDialog.Alert(owner, "Couldn't restore it", ex.Message); }
    }

    /// <summary>"2026-12-22-140501-123-v7-from-PC.zip" as "22 Dec 2026, 14:05 · version 7 (from PC)".</summary>
    static string Label(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        if (name.Length < 23 || !DateTime.TryParseExact(name[..17], "yyyy-MM-dd-HHmmss", null, default, out var at)) return name;
        var rest = name[23..].Split("-from-", 2);
        return $"{at:d MMM yyyy, HH:mm}  ·  version {rest[0]}{(rest.Length > 1 ? $" (from {rest[1]})" : "")}";
    }
}
