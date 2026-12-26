using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Orpheus.Helpers;
using Orpheus.Interop;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Views.Pages;

namespace Orpheus;

public partial class MainWindow : Window
{
    const int HotkeyId = 0x4D48; // "MH"

    AppsView? _apps;
    /// <summary>The Apps page, made the first time it's needed.</summary>
    public AppsView AppsPage => _apps ??= new();
    static bool HasApps => ConfigService.Current.ShowAppsPage;
    public SettingsView SettingsPage { get; } = new();

    HwndSource? _source;
    readonly Dictionary<string, ModuleView> _moduleViews = new();
    ClaudeView? _claude;
    NotesPage? _notes;
    LocalAiView? _localAi;
    DashView? _dash;

    public MainWindow()
    {
        InitializeComponent();
        var c = ConfigService.Current;

        Width = Math.Max(MinWidth, c.WindowWidth);
        Height = Math.Max(MinHeight, c.WindowHeight);
        if (c.WindowLeft is double l && c.WindowTop is double t && IsOnScreen(l, t))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = l;
            Top = t;
        }
        if (c.WindowMaximized) WindowState = WindowState.Maximized;

        SourceInitialized += (_, _) =>
        {
            ThemeService.ApplyChrome(this);
            _source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            _source?.AddHook(WndProc);
            SetHotkey(c.HotkeyEnabled);
        };
        Closing += OnClosing;
        StateChanged += (_, _) => UpdateMaximized();
        Loaded += (_, _) => UpdateMaximized();
        Loaded += (_, _) => { Motion.Arrive(SidebarContent, x: -14, y: 0, ms: 320); Motion.Arrive(Logo, x: 0, y: 6, ms: 360, delay: 120); };
        PreviewKeyDown += OnPreviewKeyDown;
        ConfigService.AppsChanged += RefreshRecent;
        // Project sessions are kept for a year: hold on to them before Claude Code tidies up.
        Loaded += async (_, _) => { await Task.Delay(TimeSpan.FromSeconds(20)); await Sessions.WorkProjects.KeepSessions(); };
        ModuleManager.ModulesChanged += RefreshModules;
        Loaded += (_, _) =>
        {
            try { Services.Notes.NotesStore.Start(); Services.Notes.NotesInbox.Start(); }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
            Link.LinkService.Start(); // before any module starts, so it opens with the latest data
            ModuleManager.AutoStart(this);
            NotificationCenter.Start();
            MemoryWatch.Start();
            BackupService.Start();
            DashData.StartSampling();
        };
        NotificationCenter.Changed += () => Dispatcher.BeginInvoke(RefreshTodayDot);
        NotificationCenter.OpenRequested += () => Dispatcher.BeginInvoke(() => { Summon(); Navigate("Today"); });
        MemoryWatch.Changed += r => Dispatcher.BeginInvoke(() => ShowMemoryBanner(r));
        NavToday.Checked += (_, _) => RefreshTodayDot();
        NavToday.Unchecked += (_, _) => RefreshTodayDot();
        RefreshTodayDot();
        StartTopBar();
        StartModulesArea();

        // Everything launched from an elevated hub inherits admin rights, usually by accident (also in Settings → Setup and updates).
        IsAdmin = IsElevated();
        AdminWarning.Visibility = IsAdmin ? Visibility.Visible : Visibility.Collapsed;
        ModulesHeader.Content = Ui.Label("Modules");
        RecentHeader.Content = Ui.Label("Recent");
        RefreshRecent();
        RefreshModules();
        ShowAppsNav();
        Navigate(c.StartPage);
    }

    static bool IsElevated()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    static bool IsOnScreen(double l, double t) =>
        l >= SystemParameters.VirtualScreenLeft - 50 && t >= SystemParameters.VirtualScreenTop - 50 &&
        l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
        t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

    /// <summary>Shows or hides the Apps page's place in the sidebar, the apps you opened recently, and the search box, which only searches apps.</summary>
    public void ShowAppsNav()
    {
        NavApps.Visibility = SearchBox.Visibility = HasApps ? Visibility.Visible : Visibility.Collapsed;
        RefreshRecent();
    }

    /// <summary>Shows "Dashboard", "Today", "Apps", "Settings", "Settings:&lt;section&gt;" (SettingsView.Sections) or "module:&lt;id&gt;".</summary>
    public void Navigate(string page)
    {
        if (page == "Apps" && !HasApps) page = "Settings:General"; // where it's switched on
        var target = page switch
        {
            "Today" => NavToday,
            "Apps" => NavApps,
            "Settings" => NavSettings,
            "Claude" => NavClaude,
            "LocalAI" => NavLocalAi,
            _ when page.StartsWith("Settings:") => NavSettings,
            "Notes" => NavNotes,
            _ when page.StartsWith("notes:") => NavNotes,
            _ when page.StartsWith("module:") => ModulesPanel.Children.OfType<RadioButton>().FirstOrDefault(r => (r.Tag as string) == page),
            _ => NavDashboard,
        } ?? NavDashboard;
        if (target.IsChecked == true) Nav_Checked(target, new RoutedEventArgs());
        else target.IsChecked = true;
        if (page.StartsWith("notes:")) _notes?.OpenNote(page["notes:".Length..]);
        if (page.StartsWith("Settings:")) SettingsPage.ShowSection(page["Settings:".Length..]);
    }

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (Host == null) return;
        var tag = (sender as RadioButton)?.Tag as string ?? "";
        if (!tag.StartsWith("module:")) _shownModule = null;
        if (tag.StartsWith("module:"))
        {
            ShowModule(tag["module:".Length..]);
            ShowPicked();
            return;
        }
        if (tag is "Dashboard" or "Today")
        {
            ShowDash(tag == "Today");
            return;
        }
        if (tag == "Claude")
        {
            ShowClaude();
            return;
        }
        if (tag == "Notes")
        {
            ShowNotes();
            return;
        }
        if (tag == "LocalAI")
        {
            ShowLocalAi();
            return;
        }
        ModuleLayer.Visibility = Visibility.Collapsed;
        Host.Visibility = Backdrop.Visibility = Visibility.Visible;
        Host.Content = tag switch
        {
            "Apps" => AppsPage,
            _ => SettingsPage,
        };
        if (Host.Content is FrameworkElement page) Motion.Arrive(page);
    }

    /// <summary>The module page on screen, so re-showing it (e.g. after the sidebar rebuilds) isn't counted as a new opening.</summary>
    string? _shownModule;

    void ShowModule(string id)
    {
        if (ModuleManager.Find(id) is not { } host) { Navigate("Dashboard"); return; }
        if (_shownModule != id) ModuleManager.RecordOpen(host.Entry);
        _shownModule = id;
        if (!_moduleViews.TryGetValue(id, out var view))
        {
            view = new ModuleView(host);
            _moduleViews[id] = view;
            ModuleLayer.Children.Add(view);
        }
        ShowInLayer(view);
        view.Activate();
    }

    /// <summary>Shows one of the pages that stay loaded (module pages, Claude, Notes, Local AI, the dashboard) and hides the rest.</summary>
    void ShowInLayer(UIElement page)
    {
        bool here = ModuleLayer.Visibility == Visibility.Visible && page.Visibility == Visibility.Visible;
        page.Visibility = Visibility.Visible;
        foreach (UIElement other in ModuleLayer.Children) if (other != page) other.Visibility = Visibility.Collapsed;
        Host.Visibility = Visibility.Collapsed;
        ModuleLayer.Visibility = Visibility.Visible;
        // Never behind an app. The dashboard draws its own, and Notes covers the whole page, so it would be drawn unseen.
        Backdrop.Visibility = page is ModuleView || page == _dash || page == _notes ? Visibility.Hidden : Visibility.Visible;
        if (!here && page is FrameworkElement f && page != _dash) Motion.Arrive(f); // the dashboard moves its own panels in
    }

    /// <summary>The dashboard and Today are one page in two arrangements, so their data and the core carry over.</summary>
    void ShowDash(bool today)
    {
        if (_dash == null)
        {
            _dash = new DashView();
            _dash.Greets += (text, left) => { Greeting.Text = text; Greeting.Margin = new Thickness(left, 0, 16, 0); ShowGreeting(); };
            ModuleLayer.Children.Add(_dash);
        }
        ShowInLayer(_dash);
        _dash.Show(today);
    }

    /// <summary>Starts a voice training session, which happens on the dashboard: its page has the microphone.</summary>
    public void TrainVoice()
    {
        Navigate("Dashboard");
        _dash?.OpenTraining();
    }

    /// <summary>Opens the Claude page with a question from the dashboard.</summary>
    public void AskClaude(string text)
    {
        Navigate("Claude");
        _claude?.Ask(text);
    }

    public static MainWindow? Current => Application.Current.MainWindow as MainWindow;

    /// <summary>The lights the dashboard is showing, if it is.</summary>
    internal Widgets.LightsWidget? Lights => _dash?.Lights;

    /// <summary>The conversations open on the Claude and Local AI pages.</summary>
    public string? ClaudeSession => _claude?.SessionKey;
    public string? LocalSession => _localAi?.SessionKey;

    /// <summary>Opens a saved conversation on the page it belongs to.</summary>
    public async void OpenSession(string key)
    {
        if (!Sessions.SessionIndex.IsClaude(key))
        {
            LocalAiPage.OpenChat(Sessions.SessionIndex.IdOf(key));
            Navigate("LocalAI");
            return;
        }
        var found = await Task.Run(() => Sessions.SessionIndex.Find(key));
        if (_claude == null) { _claude = new ClaudeView { Visibility = Visibility.Collapsed }; ModuleLayer.Children.Add(_claude); }
        if (found != null) _claude.OpenChat(found.Id, found.Folder);
        Navigate("Claude");
    }

    /// <summary>The Claude chat lives in the module layer too, so its session and scrollback survive page changes.</summary>
    void ShowClaude()
    {
        if (_claude == null)
        {
            _claude = new ClaudeView();
            ModuleLayer.Children.Add(_claude);
        }
        ShowInLayer(_claude);
        _claude.Activate();
    }

    /// <summary>Notes live in the module layer too, so the open note and its editor survive page changes.</summary>
    void ShowNotes()
    {
        if (_notes == null)
        {
            _notes = new NotesPage();
            ModuleLayer.Children.Add(_notes);
        }
        ShowInLayer(_notes);
        _notes.Activate();
    }

    /// <summary>The Local AI page lives in the module layer too, so a reply keeps streaming while you look elsewhere.</summary>
    void ShowLocalAi()
    {
        ShowInLayer(LocalAiPage);
        LocalAiPage.Activate();
    }

    /// <summary>The Local AI page, made the first time it's needed.</summary>
    public LocalAiView LocalAiPage
    {
        get
        {
            if (_localAi == null)
            {
                _localAi = new LocalAiView { Visibility = Visibility.Collapsed };
                ModuleLayer.Children.Add(_localAi);
            }
            return _localAi;
        }
    }

    void RefreshModules()
    {
        var current = ModulesPanel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;
        ModulesPanel.Children.Clear();
        var hosts = ModuleManager.SidebarOrder();

        // Drop pages of modules that were removed.
        foreach (var id in _moduleViews.Keys.Where(id => hosts.All(h => h.Entry.Id != id)).ToList())
        {
            ModuleLayer.Children.Remove(_moduleViews[id]);
            _moduleViews.Remove(id);
        }

        foreach (var h in _dotHooked) h.StateChanged -= OnModuleState;
        _dotHooked.Clear();
        _dotUpdaters.Clear();
        foreach (var host in hosts)
        {
            var row = new Grid();
            // A small dot on the right while the module runs (its words are on the dashboard and in the tooltip).
            var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, HorizontalAlignment = HorizontalAlignment.Right };
            dot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "AccentBrush");
            var glyph = Ui.Glyph(ModuleManager.Glyph(host.Entry.Icon), 16);
            glyph.HorizontalAlignment = HorizontalAlignment.Left;
            glyph.ClearValue(TextBlock.ForegroundProperty); // inherit the nav button's colour
            row.Children.Add(glyph);
            row.Children.Add(new TextBlock { Text = host.Entry.Name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(28, 0, 14, 0) });
            row.Children.Add(dot);
            var rb = new RadioButton { Content = row, GroupName = "Nav", Tag = "module:" + host.Entry.Id, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            void ShowState()
            {
                bool on = host.State == ModuleState.Running;
                dot.Visibility = on ? Visibility.Visible : Visibility.Hidden;
                rb.ToolTip = $"{host.Entry.Name} · {ModuleStateWord(host.State)}";
            }
            ShowState();
            _dotUpdaters[host] = ShowState;
            host.StateChanged += OnModuleState;
            _dotHooked.Add(host);
            rb.Styled("NavButton");
            rb.Checked += Nav_Checked;
            ModulesPanel.Children.Add(rb);
        }

        var add = new Button { HorizontalContentAlignment = HorizontalAlignment.Left, Height = 36, Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(12, 7, 8, 7), ToolTip = "Add a hub module (a project folder with a manifest.json)" };
        var addRow = new StackPanel { Orientation = Orientation.Horizontal };
        var plus = Ui.Glyph("\uE710", 12, "SubTextBrush");
        plus.Margin = new Thickness(2, 0, 16, 0);
        plus.VerticalAlignment = VerticalAlignment.Center;
        addRow.Children.Add(plus);
        addRow.Children.Add(Ui.Text("Add module", 13, "SubTextBrush"));
        add.Content = addRow;
        add.Styled("GhostButton");
        add.Click += (_, _) =>
        {
            if (ModuleManager.AddInteractive(this) is { } entry) Navigate("module:" + entry.Id);
        };
        ModulesPanel.Children.Add(add);
        ShowSidebar();

        if (current != null)
        {
            if (hosts.Any(h => "module:" + h.Entry.Id == current)) Navigate(current);
            else Navigate("Dashboard");
        }
    }

    readonly List<ModuleHost> _dotHooked = new();
    readonly Dictionary<ModuleHost, Action> _dotUpdaters = new();

    void OnModuleState() => Dispatcher.BeginInvoke(() => { foreach (var u in _dotUpdaters.Values) u(); });

    /// <summary>One plain word for a module's state, as shown on the dashboard and in tooltips.</summary>
    public static string ModuleStateWord(ModuleState s) => s switch
    {
        ModuleState.Running => "Running",
        ModuleState.Starting => "Starting",
        ModuleState.Failed => "Failed",
        _ => "Stopped",
    };

    void RefreshRecent()
    {
        RecentPanel.Children.Clear();
        var recent = (HasApps ? ConfigService.Current.Apps : [])
            .Where(a => a.LastLaunched != null)
            .OrderByDescending(a => a.LastLaunched)
            .Take(6)
            .ToList();
        foreach (var app in recent)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Ui.AppIcon(app, 20));
            var name = Ui.Text(app.Name, 13);
            name.Margin = new Thickness(12, 0, 0, 0);
            name.VerticalAlignment = VerticalAlignment.Center;
            name.MaxWidth = 140;
            row.Children.Add(name);
            var b = new Button { Content = row, HorizontalContentAlignment = HorizontalAlignment.Left, Height = 36, Margin = new Thickness(0, 0, 0, 4), Padding = new Thickness(12, 7, 8, 7), ToolTip = app.Name };
            b.Styled("GhostButton");
            var a = app;
            b.Click += (_, _) => Launcher.Launch(a);
            RecentPanel.Children.Add(b);
        }
        ShowSidebar();
    }

    public const string AdminWords = "⚠ Running as administrator: every app you launch from Orpheus will be too.";

    void SidebarToggle_Click(object sender, RoutedEventArgs e) => SetSidebar(!ConfigService.Current.SidebarIcons);

    /// <summary>The sidebar as icons only, or with names.</summary>
    public void SetSidebar(bool icons)
    {
        ConfigService.Current.SidebarIcons = icons;
        ConfigService.SaveSoon();
        ShowSidebar();
    }

    /// <summary>Lays the sidebar out for its width. Run again whenever its modules or recent apps are rebuilt.</summary>
    void ShowSidebar()
    {
        bool icons = ConfigService.Current.SidebarIcons;
        var words = icons ? Visibility.Collapsed : Visibility.Visible;
        SidebarColumn.Width = new GridLength(icons ? 65 : 232); // 40 for a button, 12 each side, and the line
        SidebarContent.Margin = icons ? new Thickness(12, 0, 12, 16) : new Thickness(16, 0, 16, 16);

        // The logo and arrow stand in a column when there's no room for a row.
        SidebarHead.Margin = icons ? new Thickness(0, 0, 0, 16) : new Thickness(12, 0, 0, 16);
        BrandName.Visibility = words;
        Brand.HorizontalAlignment = icons ? HorizontalAlignment.Center : HorizontalAlignment.Left;
        Logo.Margin = new Thickness(icons ? 0 : -2, 0, 0, 0);
        DockPanel.SetDock(Brand, icons ? Dock.Top : Dock.Left);
        DockPanel.SetDock(SidebarToggle, icons ? Dock.Top : Dock.Right);
        TodayDot.Margin = new Thickness(icons ? -2 : 8, 0, icons ? -4 : 0, icons ? 14 : 0); // takes no room beside an icon
        SidebarGlyph.Text = icons ? "\uE76C" : "\uE76B";
        SidebarToggle.ToolTip = icons ? "Show names" : "Show just the icons";
        System.Windows.Automation.AutomationProperties.SetName(SidebarToggle, (string)SidebarToggle.ToolTip);

        foreach (var nav in new[] { NavDashboard, NavToday, NavApps, NavNotes, NavClaude, NavLocalAi })
            if (nav.Content is Panel row && row.Children[0] is TextBlock glyph && row.Children[1] is TextBlock name)
            {
                name.Visibility = words;
                glyph.Margin = new Thickness(0, 0, icons ? 0 : 12, 0);
                System.Windows.Automation.AutomationProperties.SetName(nav, name.Text);
            }
        foreach (var nav in ModulesPanel.Children.OfType<RadioButton>())
            if (nav.Content is Grid row && row.Children[1] is TextBlock name && row.Children[2] is FrameworkElement dot)
            {
                name.Visibility = words;
                dot.VerticalAlignment = icons ? VerticalAlignment.Top : VerticalAlignment.Center;
                dot.Margin = icons ? new Thickness(0, -3, -7, 0) : new Thickness(0);
                System.Windows.Automation.AutomationProperties.SetName(nav, name.Text);
            }
        foreach (var b in ModulesPanel.Children.OfType<Button>().Concat(RecentPanel.Children.OfType<Button>()))
            if (b.Content is StackPanel row)
            {
                bool add = b.Parent == ModulesPanel;
                row.Children[1].Visibility = words;
                if (add) ((FrameworkElement)row.Children[0]).Margin = new Thickness(icons ? 0 : 2, 0, icons ? 0 : 16, 0);
                b.Padding = icons ? new Thickness(0, 7, 0, 7) : new Thickness(12, 7, 8, 7);
                b.HorizontalContentAlignment = icons ? HorizontalAlignment.Center : HorizontalAlignment.Left;
                if (row.Children[1] is TextBlock t) System.Windows.Automation.AutomationProperties.SetName(b, t.Text);
            }
        ModulesHeader.Visibility = words;
        // With just the icons its words go but the gap stays, so the rows still come in steps of 40.
        RecentHeader.Visibility = RecentPanel.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (RecentHeader.Content is UIElement recent) recent.Visibility = words;
        ModulesArea.Margin = new Thickness(0, icons ? 16 : 0, 0, 0);

        SearchWords.Visibility = words;
        SearchGlyph.Visibility = icons ? Visibility.Visible : Visibility.Collapsed;
        SearchBox.Padding = icons ? new Thickness(0, 8, 0, 8) : new Thickness(12, 8, 12, 8);
        System.Windows.Automation.AutomationProperties.SetName(SearchBox, "Search or run");
        AdminWarning.Text = icons ? "⚠" : AdminWords;
        AdminWarning.HorizontalAlignment = icons ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
        AdminWarning.Margin = new Thickness(icons ? 0 : 12, 0, 0, 12);
    }

    // ---------- the modules, scrolling under Orpheus's own pages ----------

    const double RowStep = 40; // a 36px button and the 4px under it

    void StartModulesArea()
    {
        ModulesArea.SizeChanged += (_, _) => FitModules();
        ModulesList.SizeChanged += (_, _) => FitModules();
        ModulesScroll.ScrollChanged += (_, _) => ShowMoreBelow();
    }

    /// <summary>
    /// When the modules don't all fit, only whole rows are shown, with an arrow under them. The arrow keeps its place when
    /// you reach the end, so nothing jumps.
    /// </summary>
    void FitModules()
    {
        double room = ModulesArea.ActualHeight, all = ModulesList.ActualHeight;
        if (room <= 0 || all <= 0) return;
        bool fits = all - 4 <= room; // the last row's gap may hang over
        MoreBelow.Tag = fits ? null : "more";
        ModulesScroll.Height = fits ? double.NaN : Math.Max(1, Math.Floor((room - MoreBelow.Height + 4) / RowStep)) * RowStep - 4;
        ShowMoreBelow();
        Dispatcher.BeginInvoke(ShowPicked, DispatcherPriority.Loaded);
    }

    void ShowMoreBelow() => MoreBelow.Visibility = MoreBelow.Tag == null ? Visibility.Collapsed
        : ModulesScroll.VerticalOffset < ModulesScroll.ScrollableHeight - 1 ? Visibility.Visible : Visibility.Hidden;

    void MoreBelow_Click(object sender, RoutedEventArgs e) =>
        SmoothScroll.Glide(ModulesScroll, ModulesScroll.VerticalOffset + Math.Max(RowStep, ModulesScroll.ViewportHeight + 4 - RowStep));

    /// <summary>Scrolls the module you're on into view, if it's out of sight.</summary>
    void ShowPicked()
    {
        if (MoreBelow.Tag == null || ModulesPanel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true) is not { } on) return;
        double top = on.TranslatePoint(new Point(), ModulesList).Y, at = ModulesScroll.VerticalOffset, view = ModulesScroll.ViewportHeight;
        if (top < at - 1) SmoothScroll.Glide(ModulesScroll, top);
        else if (top + RowStep - 4 > at + view + 1) SmoothScroll.Glide(ModulesScroll, top + RowStep - 4 - view);
    }

    /// <summary>Show, restore and focus the window (second launch, hotkey).</summary>
    public void Summon()
    {
        Show();
        if (WindowState == WindowState.Minimized)
            WindowState = ConfigService.Current.WindowMaximized ? WindowState.Maximized : WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    public void SetHotkey(bool enabled)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        Native.UnregisterHotKey(hwnd, HotkeyId);
        // A clash is reported in Settings → Setup and updates, not in the sidebar.
        HotkeyInUse = enabled && !Native.RegisterHotKey(hwnd, HotkeyId, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, 0x48);
    }

    /// <summary>Ctrl+Alt+H was wanted but another app already owns it.</summary>
    public static bool HotkeyInUse { get; private set; }
    /// <summary>Orpheus is running elevated, so everything it launches is too.</summary>
    public static bool IsAdmin { get; private set; }

    /// <summary>The sidebar's "Search or run…" box. Opens app search for now; the command palette comes later.</summary>
    void SearchBox_Click(object sender, RoutedEventArgs e) => OpenSearch();

    public void OpenSearch()
    {
        Navigate("Apps");
        if (HasApps) Dispatcher.BeginInvoke(AppsPage.FocusSearch, System.Windows.Threading.DispatcherPriority.Input);
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case Native.WM_HOTKEY when wParam.ToInt32() == HotkeyId:
                if (IsActive && WindowState != WindowState.Minimized) WindowState = WindowState.Minimized;
                else Summon();
                handled = true;
                break;

            // Our maximise button reports itself to Windows as a maximise button, so hovering it shows
            // Windows 11's Snap layouts. Windows then owns its mouse input, so hover and click are handled here.
            case Native.WM_NCHITTEST when OverMaxButton(lParam):
                handled = true;
                return Native.HTMAXBUTTON;
            case Native.WM_NCMOUSEMOVE:
                MaxButton.Tag = wParam.ToInt32() == Native.HTMAXBUTTON ? "hover" : null;
                break;
            case Native.WM_NCMOUSELEAVE:
                MaxButton.Tag = null;
                break;
            case Native.WM_NCLBUTTONDOWN when wParam.ToInt32() == Native.HTMAXBUTTON:
                handled = true;
                break;
            case Native.WM_NCLBUTTONUP when wParam.ToInt32() == Native.HTMAXBUTTON:
                handled = true;
                MaxButton.Tag = null;
                ToggleMaximized();
                break;
        }
        return IntPtr.Zero;
    }

    bool OverMaxButton(IntPtr lParam)
    {
        if (!MaxButton.IsVisible) return false;
        long v = lParam.ToInt64();
        var screen = new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF));
        try
        {
            var p = MaxButton.PointFromScreen(screen);
            return p.X >= 0 && p.Y >= 0 && p.X < MaxButton.ActualWidth && p.Y < MaxButton.ActualHeight;
        }
        catch (InvalidOperationException) { return false; }
    }

    void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void MaxButton_Click(object sender, RoutedEventArgs e) => ToggleMaximized();
    void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    void ToggleMaximized() =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    /// <summary>
    /// A maximised borderless window hangs off every screen edge by the resize frame, so pad the
    /// content back in by that much. Also swaps the maximise/restore icon.
    /// </summary>
    void UpdateMaximized()
    {
        bool max = WindowState == WindowState.Maximized;
        MaxIcon.Data = (Geometry)FindResource(max ? "RestoreIcon" : "MaximiseIcon");
        System.Windows.Automation.AutomationProperties.SetName(MaxButton, max ? "Restore" : "Maximise");
        MaxButton.ToolTip = max ? "Restore" : "Maximise";
        if (!max) { Root.Margin = new Thickness(0); return; }
        var dpi = VisualTreeHelper.GetDpi(this);
        uint ppi = (uint)Math.Round(dpi.PixelsPerInchX);
        double px = Native.GetSystemMetricsForDpi(Native.SM_CXSIZEFRAME, ppi) + Native.GetSystemMetricsForDpi(Native.SM_CXPADDEDBORDER, ppi);
        Root.Margin = new Thickness(px / dpi.DpiScaleX);
    }

    void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.F when HasApps:
            case Key.K when HasApps:
                OpenSearch();
                e.Handled = true;
                break;
            case Key.D1: Navigate("Dashboard"); e.Handled = true; break;
            case Key.D2 when HasApps: Navigate("Apps"); e.Handled = true; break;
            case Key.D3: Navigate("Settings"); e.Handled = true; break;
            case Key.D4: Navigate("Claude"); e.Handled = true; break;
            case Key.D5: Navigate("Notes"); e.Handled = true; break;
            case Key.D6: Navigate("LocalAI"); e.Handled = true; break;
            case Key.D7: Navigate("Today"); e.Handled = true; break;
            case Key.N when HasApps: Navigate("Apps"); AppsPage.AddApp(); e.Handled = true; break;
        }
    }

    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = HasApps && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        if (HasApps && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            Navigate("Apps");
            AppsPage.AddFiles(files);
        }
    }

    // ---------- notifications ----------

    /// <summary>Notifications are listed on Today; a dot beside its name says there are new ones.</summary>
    void RefreshTodayDot()
    {
        int n = NotificationCenter.Unread;
        TodayDot.Visibility = n > 0 && NavToday.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;
        System.Windows.Automation.AutomationProperties.SetHelpText(NavToday, n > 0 ? $"{n} new {(n == 1 ? "notification" : "notifications")}" : "");
    }

#if DEBUG
    internal void ShowMemoryBannerForTest(MemoryWatch.Report r) => ShowMemoryBanner(r);
    internal bool TodayDotForTest => TodayDot.Visibility == Visibility.Visible;
#endif

    // ---------- low memory ----------

    void ShowMemoryBanner(MemoryWatch.Report? r)
    {
        if (r == null) { MemoryBanner.Visibility = Visibility.Collapsed; return; }
        var row = new DockPanel();
        var dismiss = Ui.IconButton("", "Hide for 30 minutes", () => MemoryWatch.Snooze(TimeSpan.FromMinutes(30)));
        dismiss.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(dismiss, Dock.Right);
        row.Children.Add(dismiss);
        var icon = Ui.Glyph("", 16, "AccentBrush");
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 12, 0);
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);

        var info = new StackPanel();
        info.Children.Add(Ui.Text($"Your PC is low on memory: {MemoryWatch.Gb(r.FreeMb)} free of {MemoryWatch.Gb(r.TotalMb)}. Modules may start slowly or not at all.", 13, weight: FontWeights.SemiBold));
        var apps = Ui.Text("Using the most: " + string.Join(" · ", r.TopApps.Select(a => $"{a.Name} {MemoryWatch.Gb(a.Mb)}")) + ". Closing some of these helps most.", 12, "SubTextBrush");
        apps.TextWrapping = TextWrapping.Wrap;
        apps.Margin = new Thickness(0, 3, 0, 0);
        info.Children.Add(apps);
        if (r.Modules.Count > 0)
        {
            var buttons = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            foreach (var (host, mb) in r.Modules.Take(4))
            {
                var stop = new Button { Content = $"Stop {host.Entry.Name} ({MemoryWatch.Gb(mb)})", Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 4, 10, 4), FontSize = 12 };
                var h = host;
                stop.Click += (_, _) => { h.Stop("Stopped from the low-memory warning."); MemoryWatch.Check(); };
                buttons.Children.Add(stop);
            }
            info.Children.Add(buttons);
        }
        row.Children.Add(info);
        MemoryBanner.Child = row;
        MemoryBanner.Visibility = Visibility.Visible;
    }

    /// <summary>Re-reads everything after importing a settings file.</summary>
    public void ReloadAll()
    {
        ThemeService.Apply(ConfigService.Current.Theme);
        _dash?.Reload();
        _apps?.Refresh();
        ShowAppsNav();
        SettingsPage.LoadValues();
        RefreshRecent();
        ModuleManager.Reload();
        SetHotkey(ConfigService.Current.HotkeyEnabled);
    }

    bool _sent;
    static readonly TimeSpan SendWait = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Orpheus Link: the stopped modules' changes go to the other PC before this one stops answering. At most a few
    /// seconds, with a window saying why once it's long enough to notice. What doesn't make it goes next time.
    /// </summary>
    async void SendThenClose()
    {
        await Task.Yield(); // Close() isn't allowed until the Closing event has returned
        IsEnabled = false;
        Window? note = null;
        try
        {
            var sent = Link.LinkService.Sent();
            var limit = Task.Delay(SendWait);
            if (await Task.WhenAny(sent, limit, Task.Delay(400)) != sent && !limit.IsCompleted)
            {
                var skip = new TaskCompletionSource();
                note = Views.Dialogs.LinkDialogs.Sending(this, () => skip.TrySetResult());
                await Task.WhenAny(sent, limit, skip.Task);
            }
        }
        finally
        {
            _sent = true;
            _closing = false;
            note?.Close();
            Close();
        }
    }

    /// <summary>Set when Windows is signing out or shutting down: then nothing may hold the window open.</summary>
    public bool SessionIsEnding;
    bool _closing;

    void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing) { e.Cancel = true; return; } // already on its way: the last changes are being sent
        var c = ConfigService.Current;
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!r.IsEmpty)
        {
            c.WindowLeft = r.Left;
            c.WindowTop = r.Top;
            c.WindowWidth = r.Width;
            c.WindowHeight = r.Height;
        }
        c.WindowMaximized = WindowState == WindowState.Maximized;
        ConfigService.Save();
        DashData.Save();
        ModuleManager.StopAll();
        if (!_sent && !SessionIsEnding && Link.LinkService.Active && !Link.LinkService.Sent().IsCompleted)
        {
            e.Cancel = _closing = true;
            SendThenClose();
            return;
        }
        _notes?.Leave();
        TrayIcon.Remove();
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) Native.UnregisterHotKey(hwnd, HotkeyId);
    }
}
