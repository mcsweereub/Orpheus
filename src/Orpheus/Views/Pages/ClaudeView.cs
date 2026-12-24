using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Orpheus.Claude;
using Orpheus.Controls;
using Orpheus.Helpers;
using Orpheus.Interop;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Sessions;

namespace Orpheus.Views.Pages;

/// <summary>
/// Your own Claude Code (signed in with your Claude account) running inside Orpheus. The real CLI runs
/// in a pseudo console and is drawn by xterm.js, themed to look like a chat card. A composer
/// underneath takes multi-line messages and file attachments (bank statements and so on), and Claude
/// reaches Orpheus's modules through the "orpheus" MCP tools.
/// </summary>
public sealed partial class ClaudeView : UserControl
{
    const string Origin = "https://orpheus-chat.local/";

    readonly Border _card;
    readonly Grid _cardBody = new();
    readonly StackPanel _overlay = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
    readonly TextBlock _overlayTitle, _overlayText, _status;
    readonly Button _overlayButton;
    readonly TextBox _input;
    readonly TextBlock _placeholder;
    readonly WrapPanel _attachments = new();
    readonly List<string> _files = new();
    readonly Button _interrupt;
    readonly DispatcherTimer _flush;
    readonly StringBuilder _pending = new();
    readonly object _gate = new();

    readonly ModelPicker _modelPicker;
    readonly TextBlock _moduleLabel;

    WebView2? _web;
    bool _pageReady, _initialising;
    /// <summary>The module you're working on (null = the whole hub): the chat uses the model given to it.</summary>
    string? _workingOn;
    /// <summary>The model the running session was started with or last switched to ("" = default).</summary>
    string _sessionModel = "";
    PseudoConsole? _session;
    /// <summary>The conversation on this page, and the folder it runs in.</summary>
    string _chatId = "";
    string _folder = ClaudeCode.WorkingFolder;
    long _lastOutput;
    readonly SessionPanel _sessions;
    short _cols = 100, _rows = 30;
    DateTime _startedAt;
    Action? _overlayAction;

    public ClaudeView()
    {
        // Header
        var header = new DockPanel { Margin = new Thickness(24, 14, 16, 12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        _interrupt = Ui.IconButton("\uE71A", "Stop Claude's current reply (Esc)", () => _session?.Write("\x1b"));
        buttons.Children.Add(_interrupt);
        buttons.Children.Add(Ui.IconButton("\uE710", "New conversation", () => NewChat()));
        buttons.Children.Add(Ui.IconButton("\uE72C", "Restart Claude Code (carries on with this conversation)", () => Restart(_chatId, _folder)));
        buttons.Children.Add(Ui.IconButton("\uE7A7", "What Claude changed, and undo", () => Agent.ChangesDialog.Show(Window.GetWindow(this))));
        buttons.Children.Add(Ui.IconButton("\uE838", "Open working folder", () =>
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { _folder } })));
        header.Children.Add(buttons);

        // Module and model pickers
        var pickers = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(pickers, Dock.Right);
        _moduleLabel = Ui.Text("", 12.5);
        var moduleRow = new StackPanel { Orientation = Orientation.Horizontal };
        var moduleIcon = Ui.Glyph("", 12, "AccentBrush");
        moduleIcon.Margin = new Thickness(0, 0, 8, 0);
        moduleIcon.VerticalAlignment = VerticalAlignment.Center;
        _moduleLabel.VerticalAlignment = VerticalAlignment.Center;
        var moduleChevron = Ui.Glyph("", 9, "SubTextBrush");
        moduleChevron.Margin = new Thickness(8, 1, 0, 0);
        moduleChevron.VerticalAlignment = VerticalAlignment.Center;
        moduleRow.Children.Add(moduleIcon);
        moduleRow.Children.Add(_moduleLabel);
        moduleRow.Children.Add(moduleChevron);
        var modulePicker = new Button
        {
            Content = moduleRow, Padding = new Thickness(10, 5, 8, 5), VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "What you're working on. Claude switches to the model you gave that module.",
        };
        modulePicker.Styled("GhostButton");
        modulePicker.Click += (_, _) => OpenModuleMenu(modulePicker);
        _modelPicker = new ModelPicker(
            () => _workingOn != null ? ClaudeModels.ForModule(_workingOn) ?? "" : ClaudeModels.Chat,
            id => { if (_workingOn != null) ClaudeModels.SetModule(_workingOn, id); else ClaudeModels.SetChat(id); },
            () => _workingOn != null ? $"Same as chat ({ClaudeModels.Label(ClaudeModels.Chat)})" : "Claude Code default",
            () => _workingOn != null ? $"Model for {ModuleName(_workingOn)}" : "Model for the chat")
        { ToolTip = "Switch Claude's model" };
        pickers.Children.Add(modulePicker);
        pickers.Children.Add(_modelPicker);
        header.Children.Add(pickers);
        RefreshModuleLabel();

        var icon = Ui.Glyph("\uE8BD", 16, "AccentBrush");
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 12, 0);
        header.Children.Add(icon);
        var title = Ui.Text("Claude", 18, weight: FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        _status = Ui.Text("", 12.5, "SubTextBrush");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(14, 2, 0, 0);
        header.Children.Add(_status);

        // Overlay (nothing can be drawn over a WebView2, so the browser is hidden while this shows)
        _overlayTitle = Ui.Text("", 20, weight: FontWeights.SemiBold);
        _overlayTitle.HorizontalAlignment = HorizontalAlignment.Center;
        _overlayText = Ui.Text("", 13.5, "SubTextBrush");
        _overlayText.TextWrapping = TextWrapping.Wrap;
        _overlayText.TextTrimming = TextTrimming.None;
        _overlayText.TextAlignment = TextAlignment.Center;
        _overlayText.Margin = new Thickness(0, 10, 0, 0);
        _overlayButton = new Button { MinWidth = 120, Margin = new Thickness(0, 18, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        _overlayButton.Styled("AccentButton");
        _overlayButton.Click += (_, _) => _overlayAction?.Invoke();
        _overlay.Children.Add(_overlayTitle);
        _overlay.Children.Add(_overlayText);
        _overlay.Children.Add(_overlayButton);
        _cardBody.Children.Add(_overlay);

        // The terminal card
        _card = new Border { Margin = new Thickness(24, 0, 24, 12), ClipToBounds = true, Child = _cardBody, BorderThickness = new Thickness(1) };
        _card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        _card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        _card.SetResourceReference(Border.CornerRadiusProperty, "Radius");

        // Quick actions and your saved prompts
        var actions = _actions;
        actions.Margin = new Thickness(24, 0, 24, 8);
        BuildActions();

        // Composer
        _input = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 22, MaxHeight = 160, FontSize = 14,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalAlignment = VerticalAlignment.Center,
        };
        _input.Styled("BareTextBox");
        _input.SetResourceReference(TextBox.ForegroundProperty, "TextBrush");
        _input.SetResourceReference(TextBox.CaretBrushProperty, "TextBrush");
        _input.PreviewKeyDown += InputKeyDown;
        _placeholder = Ui.Text("Message Claude…  (Enter to send, Shift+Enter for a new line, drop files to attach)", 14, "SubTextBrush");
        _placeholder.IsHitTestVisible = false;
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        _placeholder.Margin = new Thickness(2, 0, 0, 0);
        _input.TextChanged += (_, _) => _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var inputGrid = new Grid();
        inputGrid.Children.Add(_placeholder);
        inputGrid.Children.Add(_input);

        var attach = Ui.IconButton("\uE723", "Attach files", PickFiles);
        attach.VerticalAlignment = VerticalAlignment.Bottom;
        var mic = Ui.IconButton("\uE720", "Dictate (Windows voice typing, Win+H). Click again to stop.", () => StartDictation());
        mic.VerticalAlignment = VerticalAlignment.Bottom;
        mic.Margin = new Thickness(0, 0, 0, 1);
        // No padding: the button's default padding left too little room and clipped the arrow's tip.
        var arrow = Ui.Glyph("\uE724", 14, "OnAccentBrush");
        arrow.HorizontalAlignment = HorizontalAlignment.Center;
        arrow.VerticalAlignment = VerticalAlignment.Center;
        var send = new Button
        {
            Content = arrow, ToolTip = "Send (Enter)", Width = 38, Height = 34, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 0),
        };
        send.Styled("AccentButton");
        send.Click += (_, _) => SendComposer();

        var composerRow = new DockPanel();
        DockPanel.SetDock(attach, Dock.Left);
        DockPanel.SetDock(send, Dock.Right);
        DockPanel.SetDock(mic, Dock.Right);
        composerRow.Children.Add(attach);
        composerRow.Children.Add(send);
        composerRow.Children.Add(mic);
        inputGrid.Margin = new Thickness(6, 0, 4, 0);
        composerRow.Children.Add(inputGrid);

        var composerStack = new StackPanel();
        _attachments.Visibility = Visibility.Collapsed;
        _attachments.Margin = new Thickness(4, 0, 0, 6);
        composerStack.Children.Add(_attachments);
        composerStack.Children.Add(composerRow);

        var composer = new Border { Margin = new Thickness(24, 0, 24, 18), Padding = new Thickness(8, 8, 8, 8), BorderThickness = new Thickness(1), Child = composerStack, AllowDrop = true };
        composer.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        composer.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        composer.SetResourceReference(Border.CornerRadiusProperty, "Radius");
        composer.PreviewDragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        composer.PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths);
            e.Handled = true;
        };
        _input.AllowDrop = true;
        _input.PreviewDragOver += (_, e) => { e.Effects = DragDropEffects.Copy; e.Handled = true; };
        _input.PreviewDrop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths);
            e.Handled = true;
        };

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(composer, Dock.Bottom);
        DockPanel.SetDock(actions, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(composer);
        root.Children.Add(actions);
        root.Children.Add(_card);
        _sessions = new SessionPanel(claude: true)
        {
            Open = OpenChat, New = p => NewChat(p), Refer = Refer, OtherOpen = () => MainWindow.Current?.LocalSession, Closing = CloseChat,
        };
        DockPanel.SetDock(_sessions, Dock.Left);
        var page = new DockPanel();
        page.Children.Add(_sessions);
        page.Children.Add(root);
        Content = page;
        SizeChanged += (_, _) => _sessions.Fit(ActualWidth);
        WorkProjects.Changed += () => Dispatcher.BeginInvoke(UpdateStatus);

        _flush = new DispatcherTimer(DispatcherPriority.Render, Dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
        _flush.Tick += (_, _) => Flush();
        ThemeService.ThemeChanged += () => Dispatcher.BeginInvoke(SendTheme);
        ClaudeModels.Changed += () => Dispatcher.BeginInvoke(() => { _modelPicker.Refresh(); ApplyModel(); });
        ModuleManager.ModulesChanged += () => Dispatcher.BeginInvoke(() =>
        {
            if (_workingOn != null && ConfigService.Current.Modules.All(m => m.Id != _workingOn)) { _workingOn = null; ApplyModel(); }
            RefreshModuleLabel();
            BuildActions();
        });
        Application.Current.Exit += (_, _) => _session?.Dispose();
        UpdateStatus();
    }

    // ---------- lifecycle ----------

    /// <summary>Called when the page is shown: sets up the terminal and starts Claude Code the first time.</summary>
    public async void Activate()
    {
        if (ClaudeCode.FindExe() == null)
        {
            ShowOverlay("Claude Code wasn't found",
                "Install Claude Code (or its VS Code extension) and sign in once, or set its location in Settings → Claude.",
                "Look again", Activate);
            return;
        }
        try
        {
            await EnsureWebView();
            if (_web == null) return;
            _overlay.Visibility = Visibility.Collapsed;
            _web.Visibility = Visibility.Visible;
            // Start in the message box; clicking the terminal still lets you answer its prompts directly.
            _ = Dispatcher.BeginInvoke(() => _input.Focus(), DispatcherPriority.Input);
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            ShowOverlay("Can't show the chat", "The Microsoft Edge WebView2 Runtime is needed. " + ex.Message);
        }
    }

    /// <summary>The conversation on this page, for the Sessions tab; null before one has been started.</summary>
    public string? SessionKey => _chatId.Length > 0 ? SessionIndex.ClaudeKey(_chatId) : null;

    /// <summary>Claude's screen keeps changing while it works, and stays still while it waits for you.</summary>
    bool Working => _session != null && Environment.TickCount64 - Interlocked.Read(ref _lastOutput) < 1500 && DateTime.UtcNow - _startedAt > TimeSpan.FromSeconds(8);

    bool MayLeave() => !Working || HubDialog.Confirm(Window.GetWindow(this), "Claude is still working", "Opening another conversation stops what it's doing here. What it has done so far is kept.", "Stop and open");

    void NewChat(WorkProject? project = null)
    {
        if (!MayLeave()) return;
        var id = Guid.NewGuid().ToString();
        if (project != null) WorkProjects.Move(SessionIndex.ClaudeKey(id), project);
        Restart(id, ClaudeCode.WorkingFolder);
        _input.Focus();
    }

    /// <summary>Before a session is deleted: if it's the one open here, a new one takes its place. False to leave it alone.</summary>
    async Task<bool> CloseChat(SessionInfo s)
    {
        if (s.Id != _chatId) return true;
        if (!MayLeave()) return false;
        Restart(Guid.NewGuid().ToString(), ClaudeCode.WorkingFolder);
        ConfigService.Current.Sessions.LastClaude = _chatId;
        await Task.Delay(800); // let Claude Code finish with the file
        return true;
    }

    void OpenChat(SessionInfo s)
    {
        if (s.Id == _chatId && _session != null) return;
        if (!Directory.Exists(s.Folder))
        {
            HubDialog.Alert(Window.GetWindow(this), "Its folder is gone", $"Claude Code can only carry on a conversation in the folder it was held in, and {s.Folder} no longer exists. Other chats in its project can still look things up in it.");
            return;
        }
        if (!MayLeave()) return;
        // Two programs writing to one conversation would tangle it.
        if (DateTime.Now - s.Updated < TimeSpan.FromMinutes(3) && s.Id != _justLeft && s.Source != SessionIndex.Dashboard)
        {
            if (!HubDialog.Confirm(Window.GetWindow(this), "It may be open somewhere else", $"\"{WorkProjects.NameOf(s.Key, s.Title)}\" was used moments ago{(s.Source.Length > 0 ? $" in {s.Source}" : "")}. Orpheus will open a copy, so the original isn't disturbed.", "Open a copy")) return;
            var id = Guid.NewGuid().ToString();
            if (WorkProjects.Of(s.Key) is { } p) WorkProjects.Move(SessionIndex.ClaudeKey(id), p);
            Restart(id, s.Folder, copyOf: s.Id);
        }
        else Restart(s.Id, s.Folder);
        _input.Focus();
    }

    /// <summary>Opens a conversation from elsewhere in Orpheus (the dashboard, or a project on the Local AI page).</summary>
    public void OpenChat(string id, string folder)
    {
        if (id == _chatId && _session != null) return;
        if (_pageReady) { if (MayLeave()) Restart(id, folder); }
        else (_chatId, _folder) = (id, folder); // it opens with this one once the page has loaded
    }

    /// <summary>Points Claude at another conversation in the project; it reads it with Orpheus's tools.</summary>
    void Refer(SessionInfo s)
    {
        var text = $"Look at our earlier conversation \"{WorkProjects.NameOf(s.Key, s.Title)}\" ({s.Key}) in this project. ";
        _input.Text = _input.Text.Trim().Length == 0 ? text : _input.Text.TrimEnd() + "\n" + text;
        _input.CaretIndex = _input.Text.Length;
        _input.Focus();
    }

    /// <summary>Carries on with the conversation on this page, or the last one, or starts a new one.</summary>
    async void StartSession(bool continueLast)
    {
        if (_session != null || _finding) return;
        if (_chatId.Length == 0)
        {
            var last = ConfigService.Current.Sessions.LastClaude;
            SessionInfo? found = null;
            if (continueLast)
            {
                _finding = true;
                var home = ClaudeCode.WorkingFolder;
                try { found = await Task.Run(() => (last.Length > 0 ? SessionIndex.Find("claude:" + last) : null) ?? (SessionIndex.LatestIn(home) is { } id ? SessionIndex.Find("claude:" + id) : null)); }
                finally { _finding = false; }
                if (_session != null || _chatId.Length > 0) { if (_session == null) Launch(null); return; }
            }
            (_chatId, _folder) = found != null && Directory.Exists(found.Folder) ? (found.Id, found.Folder) : (Guid.NewGuid().ToString(), ClaudeCode.WorkingFolder);
        }
        Launch(null);
    }

    /// <summary>Test tool: what the page shows.</summary>
    internal async Task<string> TestScreen() => _web?.CoreWebView2 is { } core ? await core.ExecuteScriptAsync("document.querySelector('.xterm-rows')?.innerText ?? 'no terminal'") + $" [{_cols}x{_rows}, ready {_pageReady}, pending {_pending.Length}, running {_session != null}]" : "no page";

    bool _finding;
    string _justLeft = "";

    void Launch(string? copyOf)
    {
        if (_session != null) return;
        if (!Directory.Exists(_folder)) _folder = ClaudeCode.WorkingFolder;
        var model = ClaudeModels.ChatFor(_workingOn);
        if (ClaudeCode.BuildLaunch(_chatId, copyOf, model, _folder) is not { } launch)
        {
            ShowOverlay("Claude Code wasn't found", "Set its location in Settings → Claude.", "Look again", Activate);
            return;
        }
        try
        {
            var env = ClaudeCode.CleanEnvironment();
            env["COLORTERM"] = "truecolor";
            env["TERM_PROGRAM"] = "Orpheus";
            var s = PseudoConsole.Start(launch.Exe, launch.Args, _folder, env, _cols, _rows);
            _startedAt = DateTime.UtcNow;
            _sessionModel = model;
            s.Output += text => { Interlocked.Exchange(ref _lastOutput, Environment.TickCount64); lock (_gate) if (_session == null || _session == s) _pending.Append(text); };
            s.Exited += code => Dispatcher.BeginInvoke(() => OnExited(s, code));
            _session = s;
            _flush.Start();
            ConfigService.Current.Sessions.LastClaude = _chatId;
            ConfigService.SaveSoon();
            _sessions.SetCurrent(SessionKey);
            _sessions.Refresh();
            UpdateStatus();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        {
            ShowOverlay("Claude Code didn't start", ex.Message, "Try again", () => { HideOverlay(); Launch(copyOf); });
        }
    }

    void OnExited(PseudoConsole s, int code)
    {
        if (_session != s) return;
        Flush();
        _session = null;
        s.Dispose();
        UpdateStatus();
        // Quitting straight after starting means something's wrong: say so instead of restarting on the next key.
        if (DateTime.UtcNow - _startedAt < TimeSpan.FromSeconds(10) && code != 0)
        {
            ShowOverlay("Claude Code stopped straight away", $"It exited with code {code} as it started. Check that it runs in a normal terminal (try \"claude\" in Windows Terminal), then try again.",
                "Try again", () => { HideOverlay(); Post(new { t = "clear" }); StartSession(true); });
            return;
        }
        WriteNote(code == 0 ? "Claude Code closed. Press Enter or use ⟳ to start it again." : $"Claude Code stopped with exit code {code} (its message is above). Press Enter or use ⟳ to start it again.");
        UpdateStatus();
    }

    void Restart(string id, string folder, string? copyOf = null)
    {
        _justLeft = _chatId;
        (_chatId, _folder) = (id, folder);
        HideOverlay();
        var old = _session;
        _session = null;
        old?.Kill();
        old?.Dispose();
        lock (_gate) _pending.Clear();
        Post(new { t = "clear" });
        if (_pageReady) { if (_chatId.Length > 0) Launch(copyOf); else StartSession(true); }
        UpdateStatus();
    }

    void UpdateStatus()
    {
        _status.Text = _session != null ? $"Running in {_folder}" : "Not running";
        if (SessionKey is { } key && WorkProjects.Of(key) is { } p) _status.Text = $"{p.Name} · {_status.Text}";
        _status.ToolTip = _status.Text;
        _interrupt.IsEnabled = _session != null;
    }

    // ---------- models ----------

    static string ModuleName(string id) => ConfigService.Current.Modules.FirstOrDefault(m => m.Id == id)?.Name ?? id;

    void RefreshModuleLabel() => _moduleLabel.Text = _workingOn == null ? "All of Orpheus" : ModuleName(_workingOn);

    void OpenModuleMenu(Button anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        menu.Items.Add(new MenuItem { Header = "Working on", IsEnabled = false });
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("All of Orpheus", () => SetWorkingOn(null), _workingOn == null));
        foreach (var m in ConfigService.Current.Modules)
        {
            var id = m.Id;
            var model = ClaudeModels.ForModule(id);
            menu.Items.Add(Ui.Item(model != null ? $"{m.Name}  ·  {ClaudeModels.Label(model)}" : m.Name, () => SetWorkingOn(id), _workingOn == id));
        }
        if (ConfigService.Current.Modules.Count == 0) menu.Items.Add(new MenuItem { Header = "No modules added yet", IsEnabled = false });
        menu.IsOpen = true;
    }

    void SetWorkingOn(string? moduleId)
    {
        _workingOn = moduleId;
        RefreshModuleLabel();
        _modelPicker.Refresh();
        ApplyModel();
    }

    /// <summary>Switches the running session to the model for what you're working on (with /model), if it differs.</summary>
    void ApplyModel()
    {
        var model = ClaudeModels.ChatFor(_workingOn);
        if (_session is not { } s || model == _sessionModel) return;
        _sessionModel = model;
        // Typed rather than pasted, so Claude Code treats it as a command. Ids are validated: no control characters.
        s.Write("/model " + (model.Length > 0 ? model : "default"));
        _ = Task.Delay(120).ContinueWith(_ => s.Write("\r"));
    }

    // ---------- overlay ----------

    void ShowOverlay(string title, string text, string? action = null, Action? onAction = null)
    {
        if (_web != null) _web.Visibility = Visibility.Collapsed;
        _overlay.Visibility = Visibility.Visible;
        _overlayTitle.Text = title;
        _overlayText.Text = text;
        _overlayButton.Visibility = action == null ? Visibility.Collapsed : Visibility.Visible;
        _overlayButton.Content = action;
        _overlayAction = onAction;
    }

    void HideOverlay()
    {
        _overlay.Visibility = Visibility.Collapsed;
        if (_web != null) _web.Visibility = Visibility.Visible;
    }
}
