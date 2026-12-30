using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Orpheus.Controls;
using Orpheus.Helpers;
using Orpheus.Modules;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

/// <summary>
/// Shows a hub module's web UI inside Orpheus (the contract's iframe option) in an embedded
/// Edge (WebView2) view. The view is locked to the module's own loopback origin: other links open
/// in the system browser, and the page gets no access to Orpheus, permissions or the file system.
/// </summary>
public sealed class ModuleView : UserControl
{
    readonly ModuleHost _host;
    readonly Grid _body = new();
    readonly LoadingCover _cover = new();
    readonly TextBlock _status;
    readonly Button _link;
    readonly System.Windows.Shapes.Ellipse _statusDot;
    readonly Button _reload, _restart, _stop;
    WebView2? _web;
    string _shownToken = "";
    bool _initialising;

    public ModuleView(ModuleHost host)
    {
        _host = host;

        // Header
        var header = new DockPanel { Margin = new Thickness(24, 14, 16, 12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        _reload = Ui.IconButton("", "Reload page", Reload);
        _restart = Ui.IconButton("", "Restart backend", () => _ = Restart());
        _stop = Ui.IconButton("", "Stop backend", () => _host.Stop());
        var log = Ui.IconButton("", "Open log", OpenLog);
        foreach (var b in new[] { _reload, _restart, _stop, log }) buttons.Children.Add(b);
        header.Children.Add(buttons);

        var icon = Ui.Glyph(ModuleManager.Glyph(host.Entry.Icon), 16, "SubTextBrush");
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 12, 0);
        header.Children.Add(icon);
        var title = Ui.Text(host.Entry.Name, 16, weight: FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        // Just a dot and a word ("running", "stopped"). The port is a developer detail: it's in the tooltip.
        _statusDot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 1, 8, 0) };
        header.Children.Add(_statusDot);
        _status = Ui.Text("", 13, "FaintBrush");
        _status.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_status);
        // Orpheus Link, only when there's something to say ("not synced: other PC offline"). Click for the choice or the settings.
        _link = new Button { FontSize = 12, Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(12, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
        _link.Styled("GhostButton");
        _link.Click += (_, _) => _ = LinkClicked();
        header.Children.Add(_link);

        _body.Children.Add(_cover); // while starting, stopped, failed or opening its page

        var border = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = _body };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(border);
        Content = root;

        _host.StateChanged += () => Dispatcher.BeginInvoke(Update);
        Link.LinkService.StatusChanged += id => { if (id == _host.Entry.Id) ShowLinkStatus(); };
        IsVisibleChanged += (_, _) => ModuleManager.SetShowing(_host, IsVisible);
        Update();
    }

    /// <summary>Called when the user opens this module: starts the backend if it isn't running.</summary>
    public void Activate()
    {
        if (_host.State is ModuleState.Stopped) _ = Start();
    }

    async Task Start() => await ModuleManager.StartAsync(_host, Window.GetWindow(this));

    async Task Restart() => await _host.RestartAsync(m => ModuleManager.Approve(Window.GetWindow(this), m, changed: true));

    void Update()
    {
        var name = _host.Entry.Name;
        bool running = _host.State == ModuleState.Running;
        _reload.IsEnabled = running;
        _stop.IsEnabled = _host.State is ModuleState.Running or ModuleState.Starting;
        _restart.IsEnabled = _host.State != ModuleState.Starting;

        _status.Text = MainWindow.ModuleStateWord(_host.State);
        _statusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, _host.State switch
        {
            ModuleState.Running => "AccentBrush",
            ModuleState.Starting => "WarningBrush",
            ModuleState.Failed => "DangerBrush",
            _ => "OffBrush",
        });
        ShowLinkStatus();
        _status.ToolTip = running ? $"Running on port {_host.Port}" : null;
        switch (_host.State)
        {
            case ModuleState.Starting:
                // The step it's on, whichever that is. Waiting for the backend counts its own seconds.
                _cover.Busy($"Starting {name}…", _host.Message is "" or "Starting…" ? "The first start can take a little while." : _host.Message,
                    counted: _host.Message.StartsWith("Waiting"));
                break;
            case ModuleState.Running:
                _ = ShowPage();
                break;
            case ModuleState.Failed:
                _cover.Say($"{name} isn't running", _host.Message, ("Try again", () => _ = Start()), ("Open log", OpenLog));
                break;
            default:
                _cover.Say($"{name} is stopped", "Its backend isn't running. Start it to use the module.", ("Start", () => _ = Start()));
                break;
        }
    }

    void ShowLinkStatus()
    {
        if (Link.LinkService.Status(_host.Entry.Id) is { } o && Link.LinkService.Describe(o) is { Show: true } d)
        {
            _link.Content = d.Text;
            _link.ToolTip = d.Tip;
            _link.SetResourceReference(ForegroundProperty, o.Kind is Link.LinkOutcomeKind.NeedsChoice or Link.LinkOutcomeKind.Failed ? "WarningBrush" : "FaintBrush");
            _link.Visibility = Visibility.Visible;
        }
        else _link.Visibility = Visibility.Collapsed;
    }

    async Task LinkClicked()
    {
        var owner = Window.GetWindow(this);
        if (Link.LinkService.Status(_host.Entry.Id) is { Kind: Link.LinkOutcomeKind.NeedsChoice, Peer: { } peer } o)
        {
            var choice = Dialogs.LinkDialogs.Choose(owner, _host.Entry.Name, o);
            if (choice == Link.LinkChoice.Later) return;
            _link.IsEnabled = false;
            var r = await Link.LinkService.Resolve(peer, _host.Entry.Id, choice, owner);
            _link.IsEnabled = true;
            if (r.Kind == Link.LinkOutcomeKind.Failed) HubDialog.Alert(owner, "Not synced", r.Detail + "\n\nThis PC's data wasn't changed.");
        }
        else (owner as MainWindow)?.Navigate("Settings:Link");
    }

    async Task ShowPage()
    {
        try
        {
            if (_web == null) _cover.Busy($"Opening {_host.Entry.Name}…"); // the browser itself can take a few seconds to start
            await EnsureWebView();
            if (_web?.CoreWebView2 == null || _host.State != ModuleState.Running) return;
            if (_shownToken != _host.Token || _cover.PageFailed) Reload();
            else _cover.Lift();
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            _cover.Say("Can't show this module", "The Microsoft Edge WebView2 Runtime is needed to show modules. " + ex.Message);
        }
    }

    /// <summary>Loads the module page again. The token is re-sent in the fragment because the page removes it from the address.</summary>
    void Reload()
    {
        if (_web?.CoreWebView2 == null || _host.PageUri == null) return;
        _shownToken = _host.Token;
        _cover.Load(_web, _host.Entry.Name, () => _host.PageUri?.AbsoluteUri);
    }

#if DEBUG
    internal void TestReload() => Reload();
#endif

    async Task EnsureWebView()
    {
        if (_web != null || _initialising) { while (_initialising) await Task.Delay(50); return; }
        _initialising = true;
        try
        {
            var web = new WebView2 { Visibility = Visibility.Hidden };
            EmbeddedWeb.SetBackground(web, "BgColor");
            _body.Children.Insert(0, web);
            await web.EnsureCoreWebView2Async(await EmbeddedWeb.Environment());
            Lockdown(web.CoreWebView2);
            EmbeddedWeb.AddFonts(web.CoreWebView2);
            await EmbeddedWeb.ForgetSavedPages(web.CoreWebView2);
            _web = web;
            await ApplyTheme(web.CoreWebView2, reloaded: true);
            ThemeService.ThemeChanged += OnThemeChanged;
            Unloaded += (_, _) => ThemeService.ThemeChanged -= OnThemeChanged;
            // Hidden pages stop listening; coming back picks up any change made meanwhile.
            Loaded += (_, _) => { ThemeService.ThemeChanged -= OnThemeChanged; ThemeService.ThemeChanged += OnThemeChanged; OnThemeChanged(); };
        }
        finally { _initialising = false; }
    }

    // Module pages get Orpheus's colours (see EmbeddedWeb.ThemeScript for the CSS variables they can use).
    string? _themeScriptId;

    void OnThemeChanged() => Dispatcher.BeginInvoke(async () =>
    {
        if (_web?.CoreWebView2 is { } core) await ApplyTheme(core, reloaded: false);
    });

    async Task ApplyTheme(CoreWebView2 core, bool reloaded) =>
        _themeScriptId = await EmbeddedWeb.ApplyTheme(core, _themeScriptId, runNow: !reloaded);

    void Lockdown(CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreHostObjectsAllowed = false;      // no bridge from the page into Orpheus
        s.IsWebMessageEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
#if !DEBUG
        s.AreDevToolsEnabled = false;
#endif
        // Stay on the module's own origin; anything else goes to the system browser (http/https/mailto only).
        core.NavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && (_host.IsOwnOrigin(u) || e.Uri == "about:blank")) return;
            e.Cancel = true;
            OpenExternally(e.Uri);
        };
        core.FrameNavigationStarting += (_, e) =>
        {
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && (_host.IsOwnOrigin(u) || e.Uri == "about:blank")) return;
            e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (Uri.TryCreate(e.Uri, UriKind.Absolute, out var u) && _host.IsOwnOrigin(u)) core.Navigate(e.Uri);
            else OpenExternally(e.Uri);
        };
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _shownToken = "";
            _cover.Say("The page stopped working", "The embedded browser crashed. Reload to try again.", ("Reload", () => _ = ShowPage()));
        });
    }

    static void OpenExternally(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) return;
        if (u.Scheme is "http" or "https") Launcher.OpenWebPage(u.AbsoluteUri);
        else if (u.Scheme == "mailto")
        {
            try { Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { }
        }
    }

    void OpenLog()
    {
        if (File.Exists(_host.LogPath)) Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { _host.LogPath } });
        else HubDialog.Alert(Window.GetWindow(this), "No log yet", "The module hasn't written a log yet.");
    }
}
