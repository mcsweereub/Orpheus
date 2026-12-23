using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Orpheus.Helpers;
using Orpheus.LocalAi;
using Orpheus.Services;
using Orpheus.Sessions;

namespace Orpheus.Controls;

/// <summary>
/// The Sessions tab beside the Claude and Local AI chats: your projects, then this page's earlier conversations by date.
/// It folds away to a thin strip. Projects hold conversations from both pages; opening one goes to the page it belongs to.
/// </summary>
public sealed class SessionPanel : Border
{
    const double OpenWidth = 276, NarrowPage = 860;
    const int FirstShown = 60;

    readonly bool _claude;
    readonly StackPanel _list = new() { Margin = new Thickness(10, 0, 10, 14) };
    readonly TextBox _find;
    readonly DockPanel _open;
    readonly Button _strip;
    readonly DispatcherTimer _poll;
    List<SessionInfo> _all = new();
    bool _narrow, _peek, _loading, _again, _loaded;
    int _shown = FirstShown;
    string _drawn = "";

    /// <summary>The conversation open on this page.</summary>
    public string? Current { get; private set; }

    public Action<SessionInfo>? Open { get; init; }
    /// <summary>Start a new conversation, in a project or on its own.</summary>
    public Action<WorkProject?>? New { get; init; }
    /// <summary>Use another conversation of the same project in the open one.</summary>
    public Action<SessionInfo>? Refer { get; init; }
    public Action<SessionInfo>? Deleted { get; init; }
    /// <summary>Asked before a Claude session is deleted, to close it if it's open. False to stop.</summary>
    public Func<SessionInfo, Task<bool>>? Closing { get; init; }

    static Models.SessionSettings Settings => ConfigService.Current.Sessions;
    bool IsOpenSetting { get => _claude ? Settings.ClaudeOpen : Settings.LocalOpen; set { if (_claude) Settings.ClaudeOpen = value; else Settings.LocalOpen = value; ConfigService.SaveSoon(); } }

    public SessionPanel(bool claude)
    {
        _claude = claude;
        BorderThickness = new Thickness(0, 0, 1, 0);
        SetResourceReference(BorderBrushProperty, "LineBrush");

        var head = new DockPanel { Margin = new Thickness(18, 14, 10, 8) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        buttons.Children.Add(Ui.IconButton("\uE8F4", "New project: a group of conversations that can refer to each other", () => EditProject(null, null)));
        Button? more = null;
        more = Ui.IconButton("\uE712", "More", () => MoreMenu(more!));
        buttons.Children.Add(more);
        buttons.Children.Add(Ui.IconButton("\uE76B", "Fold the Sessions tab away", () => SetOpen(false)));
        head.Children.Add(buttons);
        var title = Ui.Text("Sessions", 15, weight: FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(title);

        _find = new TextBox { Tag = "Find a session", Margin = new Thickness(18, 0, 14, 10), FontSize = 13 };
        AutomationProperties.SetName(_find, "Find a session");
        _find.TextChanged += (_, _) => { _shown = FirstShown; Draw(); };

        var scroll = new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        _open = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(_find, Dock.Top);
        _open.Children.Add(head);
        _open.Children.Add(_find);
        _open.Children.Add(scroll);

        var stripBody = new StackPanel();
        var chevron = Ui.Glyph("\uE76C", 11, "SubTextBrush");
        chevron.HorizontalAlignment = HorizontalAlignment.Center;
        chevron.Margin = new Thickness(0, 0, 0, 12);
        stripBody.Children.Add(chevron);
        var word = Ui.Text("Sessions", 12.5, "SubTextBrush");
        word.TextTrimming = TextTrimming.None;
        word.LayoutTransform = new RotateTransform(90);
        word.HorizontalAlignment = HorizontalAlignment.Center;
        stripBody.Children.Add(word);
        _strip = new Button { Content = stripBody, Width = 34, Padding = new Thickness(0, 22, 0, 0), VerticalContentAlignment = VerticalAlignment.Top, ToolTip = "Show your sessions and projects" };
        AutomationProperties.SetName(_strip, "Show sessions");
        _strip.Styled("GhostButton");
        _strip.Click += (_, _) => SetOpen(true);

        var both = new Grid();
        both.Children.Add(_open);
        both.Children.Add(_strip);
        Child = both;

        _poll = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(20) };
        _poll.Tick += (_, _) => Refresh();
        IsVisibleChanged += (_, _) => { if (IsVisible) { _poll.Start(); Refresh(); } else _poll.Stop(); };
        WorkProjects.Changed += () => Dispatcher.BeginInvoke(Draw);
        Fold();
    }

    // ---------- folding ----------

    void SetOpen(bool open)
    {
        // On a narrow page it starts folded whatever you chose; opening it there is only for now.
        if (_narrow) _peek = open; else IsOpenSetting = open;
        Fold();
        if (open) { Refresh(); _find.Focus(); }
    }

    void Fold()
    {
        bool open = _narrow ? _peek : IsOpenSetting;
        _open.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        _strip.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        Width = open ? OpenWidth : 35;
    }

    /// <summary>Called when the page's width changes.</summary>
    public void Fit(double pageWidth)
    {
        bool narrow = pageWidth > 0 && pageWidth < NarrowPage;
        if (narrow == _narrow) return;
        _narrow = narrow;
        _peek = false;
        Fold();
    }

    // ---------- contents ----------

    public void SetCurrent(string? key)
    {
        if (Current == key) return;
        Current = key;
        Draw();
    }

    /// <summary>Reads the conversations again, in the background.</summary>
    public async void Refresh()
    {
        if (_loading) { _again = true; return; }
        _loading = true;
        try
        {
            do
            {
                _again = false;
                // Both kinds: a project may hold either.
                var all = _sample ?? await Task.Run(() => SessionIndex.List(true, true));
                _all = all;
                _loaded = true;
                var open = new HashSet<string>();
                if (Current != null) open.Add(Current);
                if (OtherOpen?.Invoke() is { } other) open.Add(other);
                WorkProjects.Update(_all.DistinctBy(s => s.Key).ToDictionary(s => s.Key), open);
                if (_sample == null) await WorkProjects.KeepSessions();
                Draw();
            } while (_again);
        }
        finally { _loading = false; }
    }

    /// <summary>The conversation open on the other page, so an unused one there isn't tidied away.</summary>
    public Func<string?>? OtherOpen { get; init; }

    List<SessionInfo>? _sample;
    /// <summary>Capture tool: made-up conversations.</summary>
    internal void ShowSample(List<SessionInfo> sample) { _sample = sample; Refresh(); }

    void Draw()
    {
        var find = _find.Text.Trim();
        bool Match(string name) => find.Length == 0 || name.Contains(find, StringComparison.OrdinalIgnoreCase);
        var byKey = _all.DistinctBy(s => s.Key).ToDictionary(s => s.Key);
        var projects = WorkProjects.All.Select(p => (P: p, Rows: p.Sessions.Select(s => (Info: byKey.GetValueOrDefault(s.Key) ??
                new SessionInfo(s.Key, s.Title, s.Updated ?? DateTime.Now, s.Folder, "", false), Gone: _loaded && s.Updated != null && !byKey.ContainsKey(s.Key)))
            .OrderByDescending(r => r.Info.Updated).ToList())).ToList();
        var loose = _all.Where(s => s.IsClaude == _claude && WorkProjects.Of(s.Key) == null && (Settings.ShowBackground || !s.Background || s.Key == Current))
            .Where(s => Match(WorkProjects.NameOf(s.Key, s.Title)) || (find.Length > 0 && Match(Where(s)))).ToList();

        // Only rebuild when something shown has changed, so the list doesn't lose your place every 20 seconds.
        var sig = string.Join("\n", loose.Take(_shown).Select(s => $"{s.Key}|{WorkProjects.NameOf(s.Key, s.Title)}|{s.Updated:g}")) + $"\n{loose.Count}|{Current}|{find}|{_loaded}|{DateTime.Today}\n" +
                  string.Join("\n", projects.Select(p => $"{p.P.Id}|{p.P.Name}|{p.P.About}|{p.P.Collapsed}|{p.P.ShareLocal}|" + string.Join(";", p.Rows.Select(r => $"{r.Info.Key},{WorkProjects.NameOf(r.Info.Key, r.Info.Title)},{r.Info.Updated:g},{r.Gone}"))));
        if (sig == _drawn) return;
        _drawn = sig;

        _list.Children.Clear();
        Heading("Projects");
        foreach (var (p, rows) in projects)
        {
            var hits = Match(p.Name) ? rows : rows.Where(r => Match(WorkProjects.NameOf(r.Info.Key, r.Info.Title))).ToList();
            if (find.Length > 0 && hits.Count == 0 && !Match(p.Name)) continue;
            bool open = !p.Collapsed || find.Length > 0;
            _list.Children.Add(ProjectRow(p, rows.Count, open));
            if (!open) continue;
            foreach (var r in hits) _list.Children.Add(Row(r.Info, r.Gone, 18));
            if (rows.Count == 0) Hint("Empty. Right-click a session to add it here.", 28);
        }
        if (projects.Count == 0) Hint("Group sessions about the same work: they can look things up in each other, and are kept for a year after you last use them. Right-click a session to start one.", 8);

        string last = "";
        foreach (var s in loose.Take(_shown))
        {
            var day = Day(s.Updated);
            if (day != last) Heading(last = day);
            _list.Children.Add(Row(s, false, 0));
        }
        if (loose.Count == 0)
        {
            Heading("Earlier");
            Hint(!_loaded ? "Looking for your sessions…" : find.Length > 0 ? "Nothing matches." : _claude ? "No Claude sessions saved on this PC yet." : "No chats saved yet.", 8);
        }
        if (loose.Count > _shown)
        {
            var b = new Button { Content = Ui.Text($"Show more ({loose.Count - _shown})", 12.5, "SubTextBrush"), Margin = new Thickness(0, 6, 0, 0) };
            b.Styled("GhostButton");
            b.Click += (_, _) => { _shown += 100; Draw(); };
            _list.Children.Add(b);
        }
    }

    static string Day(DateTime at)
    {
        int days = (DateTime.Today - at.Date).Days;
        return days <= 0 ? "Today" : days == 1 ? "Yesterday" : days < 7 ? "This week" : days < 31 ? "This month" : at.ToString(at.Year == DateTime.Today.Year ? "MMMM" : "MMMM yyyy");
    }

    void Heading(string text)
    {
        var t = Ui.Text(text, 12, "SubTextBrush", FontWeights.SemiBold);
        t.Margin = new Thickness(8, _list.Children.Count == 0 ? 2 : 16, 0, 4);
        _list.Children.Add(t);
    }

    void Hint(string text, double left)
    {
        var t = Ui.Text(text, 12.5, "SubTextBrush");
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.Margin = new Thickness(left, 2, 8, 6);
        _list.Children.Add(t);
    }

    static string Where(SessionInfo s)
    {
        if (!s.IsClaude) return s.Source.Length > 0 ? s.Source : "Local AI";
        var folder = System.IO.Path.GetFileName(s.Folder.TrimEnd('\\', '/'));
        return s.Source == SessionIndex.Dashboard || folder.Length == 0 ? (s.Source.Length > 0 ? s.Source : "Claude") : s.Source.Length > 0 ? $"{folder} · {s.Source}" : folder;
    }

    Button Row(SessionInfo s, bool gone, double indent)
    {
        var name = WorkProjects.NameOf(s.Key, s.Title);
        bool here = s.Key == Current;
        var when = s.Updated.Date == DateTime.Today ? s.Updated.ToString("HH:mm") : s.Updated.ToString("d MMM");
        var where = gone ? "no longer on this PC" : Where(s);
        var icon = Ui.Glyph(s.IsClaude ? "\uE8BD" : "\uE99A", 12, here ? "AccentBrush" : "SubTextBrush");
        icon.Margin = new Thickness(0, 3, 9, 0);
        icon.VerticalAlignment = VerticalAlignment.Top;
        var top = Ui.Text(name, 13, gone ? "SubTextBrush" : "TextBrush", here ? FontWeights.SemiBold : FontWeights.Normal);
        var date = Ui.Text(when, 11.5, "SubTextBrush");
        date.Margin = new Thickness(8, 0, 0, 0);
        var under = new DockPanel { Margin = new Thickness(0, 1, 0, 0) };
        DockPanel.SetDock(date, Dock.Right);
        under.Children.Add(date);
        under.Children.Add(Ui.Text(where, 11.5, "SubTextBrush"));
        var text = new StackPanel();
        text.Children.Add(top);
        text.Children.Add(under);
        var row = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        row.Children.Add(text);
        var b = new Button
        {
            Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 5, 8, 6), Margin = new Thickness(indent, 0, 0, 1),
            ToolTip = $"{name}\n{where}, {s.Updated:d MMMM yyyy HH:mm}" + (s.Folder.Length > 0 ? "\n" + s.Folder : "") + "\nRight-click for options",
        };
        AutomationProperties.SetName(b, $"{name}, {where}, {when}{(here ? ", open now" : "")}");
        b.Styled("GhostButton");
        if (here) b.SetResourceReference(Control.BackgroundProperty, "AccentSoftBrush");
        b.Click += (_, _) => { if (!gone && !here) Go(s); };
        b.ContextMenu = new ContextMenu();
        b.ContextMenuOpening += (_, _) => Fill(b.ContextMenu, s, gone);
        return b;
    }

    void Go(SessionInfo s)
    {
        if (s.IsClaude == _claude) { Open?.Invoke(s); if (_narrow) { _peek = false; Fold(); } return; }
        (Window.GetWindow(this) as MainWindow)?.OpenSession(s.Key);
    }

    Button ProjectRow(WorkProject p, int count, bool open)
    {
        var chevron = Ui.Glyph(open ? "\uE70D" : "\uE76C", 9, "SubTextBrush");
        chevron.Width = 12;
        chevron.Margin = new Thickness(0, 0, 8, 0);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var add = Ui.IconButton("\uE710", $"New chat in {p.Name}", () => New?.Invoke(p));
        add.Width = add.Height = 24;
        add.FontSize = 11;
        var n = Ui.Text(count.ToString(), 11.5, "SubTextBrush");
        n.VerticalAlignment = VerticalAlignment.Center;
        n.Margin = new Thickness(8, 0, 4, 0);
        var row = new DockPanel();
        DockPanel.SetDock(chevron, Dock.Left);
        DockPanel.SetDock(add, Dock.Right);
        DockPanel.SetDock(n, Dock.Right);
        row.Children.Add(chevron);
        row.Children.Add(add);
        row.Children.Add(n);
        var name = Ui.Text(p.Name, 13.5, weight: FontWeights.SemiBold);
        name.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(name);
        var b = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6, 3, 4, 3), Margin = new Thickness(0, 2, 0, 1), ToolTip = p.About.Length > 0 ? $"{p.Name}\n{Conversation.Shorten(p.About, 200)}" : p.Name };
        AutomationProperties.SetName(b, $"Project {p.Name}, {count} sessions, {(open ? "open" : "folded")}");
        b.Styled("GhostButton");
        add.Click += (_, e) => e.Handled = true; // it sits inside the project's own button
        b.Click += (_, _) => { p.Collapsed = !p.Collapsed; WorkProjects.Save(); };
        var menu = new ContextMenu();
        menu.Items.Add(Ui.Item("New chat here", () => New?.Invoke(p)));
        menu.Items.Add(Ui.Item("Edit project…", () => EditProject(p, null)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Remove project…", () =>
        {
            if (HubDialog.Confirm(Window.GetWindow(this), $"Remove {p.Name}?", "Its sessions are kept and go back to the list by date, but Claude Code clears its own after about a month. They just stop being grouped, and can't look things up in each other.", "Remove"))
                WorkProjects.Remove(p);
        }));
        b.ContextMenu = menu;
        return b;
    }

    // ---------- menus ----------

    void Fill(ContextMenu menu, SessionInfo s, bool gone)
    {
        menu.Items.Clear();
        if (!gone)
        {
            var open = Ui.Item(s.IsClaude == _claude ? "Open" : s.IsClaude ? "Open on the Claude page" : "Open on the Local AI page", () => Go(s));
            open.IsEnabled = s.Key != Current;
            menu.Items.Add(open);
            var refer = Ui.Item("Refer to it in this chat", () => Refer?.Invoke(s));
            refer.IsEnabled = Current != null && WorkProjects.SameProject(Current, s.Key) && MayRefer(s);
            refer.ToolTip = refer.IsEnabled ? null : "Both chats need to be in the same project" + (_claude && !s.IsClaude ? ", with Claude allowed to read its Local AI chats" : "");
            ToolTipService.SetShowOnDisabled(refer, true);
            menu.Items.Add(refer);
            menu.Items.Add(new Separator());
        }
        var mine = WorkProjects.Of(s.Key);
        var to = new MenuItem { Header = mine == null ? "Add to project" : "Move to project" };
        foreach (var p in WorkProjects.All)
        {
            var project = p;
            to.Items.Add(Ui.Item(p.Name, () => WorkProjects.Move(s.Key, project, gone ? null : s), p == mine));
        }
        if (to.Items.Count > 0) to.Items.Add(new Separator());
        to.Items.Add(Ui.Item("New project…", () => EditProject(null, s)));
        menu.Items.Add(to);
        if (mine != null) menu.Items.Add(Ui.Item($"Take out of {mine.Name}", () => WorkProjects.Move(s.Key, null)));
        menu.Items.Add(Ui.Item("Rename…", () =>
        {
            if (HubDialog.Prompt(Window.GetWindow(this), "Rename session", "The name is only used in Orpheus. Leave it empty to go back to its own title.", WorkProjects.NameOf(s.Key, s.Title)) is { } name)
                WorkProjects.Rename(s.Key, name == s.Title ? "" : name);
        }));
        if (s.IsClaude && !gone)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Item("Delete…", () => DeleteClaude(s)));
        }
        if (!s.IsClaude && !gone)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Ui.Item("Delete…", () =>
            {
                if (!HubDialog.Confirm(Window.GetWindow(this), "Delete this chat?", $"\"{WorkProjects.NameOf(s.Key, s.Title)}\" will be removed from this PC.", "Delete")) return;
                Deleted?.Invoke(s);
                ChatStore.Delete(s.Id);
                WorkProjects.Forget(s.Key);
                Refresh();
            }));
        }
    }

    async void DeleteClaude(SessionInfo s)
    {
        var owner = Window.GetWindow(this);
        var name = WorkProjects.NameOf(s.Key, s.Title);
        bool mine = s.Key == Current || s.Key == (_claude ? null : MainWindow.Current?.ClaudeSession);
        if (!mine && DateTime.Now - s.Updated < TimeSpan.FromMinutes(3) && s.Source != SessionIndex.Dashboard)
        {
            HubDialog.Alert(owner, "It may be open somewhere else", $"\"{name}\" was used moments ago{(s.Source.Length > 0 ? $" in {s.Source}" : "")}. Close it there and try again in a few minutes.");
            return;
        }
        if (!HubDialog.Confirm(owner, "Delete this session?", $"\"{name}\" goes to the Recycle Bin. It also disappears from Claude Code, VS Code and anywhere else that shows it.", "Delete")) return;
        if (mine && !_claude) { HubDialog.Alert(owner, "It's open on the Claude page", "Open another conversation there first."); return; }
        if (Closing != null && !await Closing(s)) return;
        if (await Task.Run(() => SessionArchive.Delete(s.Id)) is { } problem) { HubDialog.Alert(owner, "It couldn't be deleted", problem); return; }
        WorkProjects.Forget(s.Key);
        Refresh();
    }

    bool MayRefer(SessionInfo s) => !_claude || s.IsClaude || WorkProjects.Of(s.Key)?.ShareLocal == true;

    void MoreMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(Ui.Item("Refresh", Refresh));
        if (_claude)
            menu.Items.Add(Ui.Item("Show Night Shift and background sessions", () => { Settings.ShowBackground = !Settings.ShowBackground; ConfigService.SaveSoon(); Draw(); }, Settings.ShowBackground));
        else
            menu.Items.Add(Ui.Item("Open the chats folder", () =>
            {
                System.IO.Directory.CreateDirectory(ChatStore.Folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { ChatStore.Folder } })?.Dispose();
            }));
        menu.IsOpen = true;
    }

    /// <summary>The form for a new project (optionally with its first conversation) or an existing one.</summary>
    internal void EditProject(WorkProject? existing, SessionInfo? first)
    {
        var name = new TextBox { Text = existing?.Name ?? "", Tag = "e.g. Kitchen renovation", Margin = new Thickness(0, 6, 0, 0) };
        var about = new TextBox
        {
            Text = existing?.About ?? "", Tag = "Optional. Goals, decisions, anything every chat should know", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            MinHeight = 80, MaxHeight = 200, MaxLength = 4000, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 0),
        };
        var note = Ui.Text("Let Claude read this project's Local AI chats. What it reads is sent to Anthropic, like anything you type to Claude.", 13);
        note.TextWrapping = TextWrapping.Wrap;
        note.TextTrimming = TextTrimming.None;
        var share = new CheckBox { Content = note, IsChecked = existing?.ShareLocal ?? false, Margin = new Thickness(0, 14, 0, 0) };
        var form = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        form.Children.Add(Ui.Text("Name", 12.5, "SubTextBrush"));
        form.Children.Add(name);
        var l = Ui.Text("What it's about (given to every chat in it)", 12.5, "SubTextBrush");
        l.Margin = new Thickness(0, 12, 0, 0);
        form.Children.Add(l);
        form.Children.Add(about);
        form.Children.Add(share);
        name.Loaded += (_, _) => name.Focus();
        if (!HubDialog.Form(Window.GetWindow(this), existing == null ? "New project" : "Edit project", existing == null ? "Chats in a project can look things up in each other." : "", form,
                existing == null ? "Create" : "Save", () => name.Text.Trim().Length > 0 ? null : "Give it a name.")) return;
        var p = existing ?? new WorkProject();
        (p.Name, p.About, p.ShareLocal) = (name.Text.Trim(), about.Text.Trim(), share.IsChecked == true);
        if (existing != null) { WorkProjects.Save(); return; }
        WorkProjects.Add(p);
        if (first != null) WorkProjects.Move(first.Key, p, first);
    }
}
