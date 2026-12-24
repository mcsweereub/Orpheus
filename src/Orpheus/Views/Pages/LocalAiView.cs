using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Threading;
using Orpheus.Controls;
using Orpheus.Helpers;
using Orpheus.LocalAi;
using Orpheus.Services;
using Orpheus.Sessions;

namespace Orpheus.Views.Pages;

/// <summary>
/// Chat with the models in Ollama on this PC. Laid out like the Claude page (header with pickers, one card, quick
/// action chips, the composer), but drawn natively: replies stream into a read-only document with Markdown, and
/// the model, its speed and token count show under each reply. Models are grouped as Efficient and Uncensored
/// (abliterated); an uncensored model is labelled in the chat while it's active. Night Shift jobs can be queued
/// from the conversation (LocalAiView.NightShift.cs).
/// </summary>
public sealed partial class LocalAiView : UserControl
{
    readonly TextBlock _status;
    readonly RadioButton _efficientChip, _uncensoredChip;
    readonly Button _modelButton, _loadButton, _stop, _send;
    readonly TextBlock _modelLabel, _sendGlyph;
    readonly Border _uncensoredBanner;
    readonly Border _card;
    readonly Grid _cardBody = new();
    readonly FlowDocumentScrollViewer _viewer;
    readonly FlowDocument _doc = new();
    readonly StackPanel _overlay = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 520 };
    readonly TextBlock _overlayTitle, _overlayText;
    readonly Button _overlayButton;
    Action? _overlayAction;
    readonly TextBox _input;
    readonly TextBlock _placeholder;
    readonly WrapPanel _actions = new(), _refs = new() { Margin = new Thickness(4, 0, 0, 6), Visibility = Visibility.Collapsed };
    readonly SessionPanel _sessions;
    readonly DispatcherTimer _flush, _poll;

    List<OllamaModel> _models = new();
    List<LoadedModel> _loaded = new();
    string _model = "";
    string? _ollamaError;
    string _version = "";
    bool _started, _busyLoading, _sample;

    Conversation _chat = new();
    // The reply being written: its text arrives on a worker thread and is drawn by the flush timer.
    CancellationTokenSource? _cts;
    ChatMessage? _live;
    Section? _liveSection;
    readonly StringBuilder _pendingText = new(), _pendingThinking = new();
    readonly object _gate = new();

    public LocalAiView()
    {
        // Header
        var header = new DockPanel { Margin = new Thickness(24, 14, 16, 12) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(buttons, Dock.Right);
        _stop = Ui.IconButton("\uE71A", "Stop the reply (Esc)", StopReply);
        buttons.Children.Add(_stop);
        buttons.Children.Add(Ui.IconButton("\uE710", "New chat", () => NewChat()));
        buttons.Children.Add(Ui.IconButton("\uE713", "Local AI settings", () => (Window.GetWindow(this) as MainWindow)?.Navigate("Settings:LocalAi")));
        header.Children.Add(buttons);

        // Group chips, model picker, load/unload
        var pickers = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(pickers, Dock.Right);
        _efficientChip = GroupChip("Efficient", "Official models: faster and more accurate", false);
        _uncensoredChip = GroupChip("Uncensored", "Abliterated models: refusals removed, measured less accurate", true);
        pickers.Children.Add(_efficientChip);
        pickers.Children.Add(_uncensoredChip);
        _modelLabel = Ui.Text("", 12.5);
        _modelLabel.VerticalAlignment = VerticalAlignment.Center;
        _modelLabel.MaxWidth = 260;
        var chevron = Ui.Glyph("\uE70D", 9, "SubTextBrush");
        chevron.Margin = new Thickness(8, 1, 0, 0);
        chevron.VerticalAlignment = VerticalAlignment.Center;
        var mIcon = Ui.Glyph("\uE950", 12, "AccentBrush");
        mIcon.Margin = new Thickness(0, 0, 8, 0);
        mIcon.VerticalAlignment = VerticalAlignment.Center;
        var mRow = new StackPanel { Orientation = Orientation.Horizontal };
        mRow.Children.Add(mIcon);
        mRow.Children.Add(_modelLabel);
        mRow.Children.Add(chevron);
        _modelButton = new Button { Content = mRow, Padding = new Thickness(10, 5, 8, 5), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), ToolTip = "Choose the model" };
        _modelButton.Styled("GhostButton");
        _modelButton.Click += (_, _) => OpenModelMenu();
        pickers.Children.Add(_modelButton);
        _loadButton = new Button { Padding = new Thickness(10, 4, 10, 4), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        _loadButton.Click += (_, _) => ToggleLoaded();
        pickers.Children.Add(_loadButton);
        header.Children.Add(pickers);

        var icon = Ui.Glyph("\uE99A", 16, "AccentBrush");
        icon.VerticalAlignment = VerticalAlignment.Center;
        icon.Margin = new Thickness(0, 0, 12, 0);
        header.Children.Add(icon);
        var title = Ui.Text("Local AI", 18, weight: FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        _status = Ui.Text("", 12.5, "SubTextBrush");
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.Margin = new Thickness(14, 2, 0, 0);
        header.Children.Add(_status);

        // The label shown while an uncensored model is active.
        var bannerText = Ui.Text("Uncensored model (abliterated): its refusals were removed and it measured less accurate than the official models. Check anything it states as fact.", 12.5, "TextBrush");
        bannerText.TextWrapping = TextWrapping.Wrap;
        bannerText.TextTrimming = TextTrimming.None;
        var bannerIcon = Ui.Glyph("\uE7BA", 14, "WarningBrush");
        bannerIcon.Margin = new Thickness(0, 1, 10, 0);
        bannerIcon.VerticalAlignment = VerticalAlignment.Top;
        var bannerRow = new DockPanel();
        DockPanel.SetDock(bannerIcon, Dock.Left);
        bannerRow.Children.Add(bannerIcon);
        bannerRow.Children.Add(bannerText);
        _uncensoredBanner = new Border { Child = bannerRow, Margin = new Thickness(24, 0, 24, 10), Padding = new Thickness(14, 8, 14, 8), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
        _uncensoredBanner.SetResourceReference(Border.BorderBrushProperty, "WarningBrush");
        _uncensoredBanner.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        _uncensoredBanner.SetResourceReference(Border.CornerRadiusProperty, "Radius");

        // The conversation
        _doc.SetResourceReference(FlowDocument.FontFamilyProperty, "HubFont");
        _doc.SetResourceReference(FlowDocument.ForegroundProperty, "TextBrush");
        _doc.FontSize = 14;
        _doc.LineHeight = 21;
        _doc.PagePadding = new Thickness(28, 20, 28, 20);
        _viewer = new FlowDocumentScrollViewer
        {
            Document = _doc, IsToolBarVisible = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = true, IsSelectionEnabled = true,
        };
        _viewer.SizeChanged += (_, _) => FitPage();
        _cardBody.Children.Add(_viewer);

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
        _overlay.Visibility = Visibility.Collapsed;
        _cardBody.Children.Add(_overlay);

        _card = new Border { Margin = new Thickness(24, 0, 24, 12), ClipToBounds = true, Child = _cardBody, BorderThickness = new Thickness(1) };
        _card.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        _card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        _card.SetResourceReference(Border.CornerRadiusProperty, "Radius");

        _actions.Margin = new Thickness(24, 0, 24, 8);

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
        _placeholder = Ui.Text("Message the local model…  (Enter to send, Shift+Enter for a new line)", 14, "SubTextBrush");
        _placeholder.IsHitTestVisible = false;
        _placeholder.VerticalAlignment = VerticalAlignment.Center;
        _placeholder.Margin = new Thickness(2, 0, 0, 0);
        _input.TextChanged += (_, _) => _placeholder.Visibility = _input.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var inputGrid = new Grid { Margin = new Thickness(6, 0, 4, 0) };
        inputGrid.Children.Add(_placeholder);
        inputGrid.Children.Add(_input);

        _sendGlyph = Ui.Glyph("\uE724", 14, "OnAccentBrush");
        _sendGlyph.HorizontalAlignment = HorizontalAlignment.Center;
        _sendGlyph.VerticalAlignment = VerticalAlignment.Center;
        _send = new Button
        {
            Content = _sendGlyph, ToolTip = "Send (Enter)", Width = 38, Height = 34, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(6, 0, 0, 0),
        };
        _send.Styled("AccentButton");
        _send.Click += (_, _) => { if (_cts != null) StopReply(); else SendComposer(); };

        var composerRow = new DockPanel();
        DockPanel.SetDock(_send, Dock.Right);
        composerRow.Children.Add(_send);
        composerRow.Children.Add(inputGrid);
        var composer = new Border { Margin = new Thickness(24, 0, 24, 18), Padding = new Thickness(8), BorderThickness = new Thickness(1) };
        var composerStack = new StackPanel();
        composerStack.Children.Add(_refs);
        composerStack.Children.Add(composerRow);
        composer.Child = composerStack;
        composer.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        composer.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        composer.SetResourceReference(Border.CornerRadiusProperty, "Radius");

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_uncensoredBanner, Dock.Top);
        DockPanel.SetDock(composer, Dock.Bottom);
        DockPanel.SetDock(_actions, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(_uncensoredBanner);
        root.Children.Add(composer);
        root.Children.Add(_actions);
        root.Children.Add(_card);
        _sessions = new SessionPanel(claude: false)
        {
            Open = s => OpenChat(s.Id), New = NewChat, Refer = s => Refer(s.Key), OtherOpen = () => MainWindow.Current?.ClaudeSession,
            Deleted = s =>
            {
                _deleted.Add(s.Id);
                if (s.Id != _chat.Id) return;
                if (_cts != null) StopReply();
                _chat = new Conversation();
                Render();
            },
        };
        DockPanel.SetDock(_sessions, Dock.Left);
        var page = new DockPanel();
        page.Children.Add(_sessions);
        page.Children.Add(root);
        Content = page;
        SizeChanged += (_, _) => _sessions.Fit(ActualWidth);
        WorkProjects.Changed += () => Dispatcher.BeginInvoke(ShowRefs);

        _flush = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(70) };
        _flush.Tick += (_, _) => FlushLive();
        // Loaded models leave memory after the keep-alive time; check now and then while the page is open.
        _poll = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(15) };
        _poll.Tick += async (_, _) => await RefreshLoaded();
        IsVisibleChanged += (_, _) => { if (IsVisible && _started && !_sample) _poll.Start(); else _poll.Stop(); };

        LocalModels.Changed += () => Dispatcher.BeginInvoke(async () => { if (_started && !_sample) await RefreshModels(); });

        BuildActions();
        UpdateModelUi();
        Render();
    }

    RadioButton GroupChip(string text, string tip, bool uncensored)
    {
        var rb = new RadioButton { Content = text, GroupName = "LocalAiGroup", ToolTip = tip, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        rb.Styled("ChipButton");
        rb.Click += (_, _) => SwitchGroup(uncensored);
        return rb;
    }

    // ---------- lifecycle ----------

    /// <summary>Called when the page is shown: opens the last chat the first time, and checks Ollama.</summary>
    public async void Activate()
    {
        if (!_started)
        {
            _started = true;
            if (!_sample && ConfigService.Current.LocalAi.ContinueLast && ChatStore.LatestId() is { } id && ChatStore.Load(id) is { } last)
            {
                _chat = last;
                Render();
            }
        }
        if (!_sample)
        {
            _poll.Start();
            await RefreshModels();
        }
        _ = Dispatcher.BeginInvoke(() => _input.Focus(), DispatcherPriority.Input);
    }

    /// <summary>Asks Ollama for its models and what's loaded, and settles which model is in use.</summary>
    public async Task RefreshModels()
    {
        if (_sample) return;
        _status.Text = "Checking Ollama…";
        try
        {
            var tags = Ollama.Tags();
            var ps = Ollama.Loaded();
            var ver = Ollama.Version();
            await Task.WhenAll(tags, ps, ver);
            _models = tags.Result;
            _loaded = ps.Result;
            _version = ver.Result;
            _ollamaError = null;
            HideOverlay();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            _models = new();
            _loaded = new();
            _ollamaError = ex is TaskCanceledException ? "Ollama didn't answer." : ex.Message;
            ShowOverlay("Ollama isn't running", $"Nothing answered at {Ollama.BaseUrl}. Start Ollama, or check its address in Settings → Local AI.",
                Ollama.FindExe() != null ? "Start Ollama" : "Look again", StartOllama);
        }
        PickModel();
        UpdateModelUi();
        if (_models.Count == 0 && _ollamaError == null)
            ShowOverlay("No models yet", "Ollama is running but has no models. Pull one in Settings → Local AI (for example qwen3.5:4b).", "Open settings",
                () => (Window.GetWindow(this) as MainWindow)?.Navigate("Settings:LocalAi"));
    }

    async Task RefreshLoaded()
    {
        if (_ollamaError != null || _sample) return;
        try { _loaded = await Ollama.Loaded(); UpdateModelUi(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException) { }
    }

    async void StartOllama()
    {
        _overlayButton.IsEnabled = false;
        _overlayText.Text = "Starting Ollama…";
        var problem = await Ollama.EnsureRunning();
        _overlayButton.IsEnabled = true;
        if (problem != null) _overlayText.Text = problem;
        else await RefreshModels();
    }

    // ---------- chat ----------

    void InputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
        {
            e.Handled = true;
            SendComposer();
        }
        else if (e.Key == Key.Escape && _cts != null)
        {
            e.Handled = true;
            StopReply();
        }
    }

    void SendComposer()
    {
        var text = _input.Text.Trim();
        if (text.Length == 0 || _cts != null) return;
        if (_model.Length == 0 || _ollamaError != null)
        {
            HubDialog.Alert(Window.GetWindow(this), "No model to talk to", _ollamaError != null
                ? "Ollama isn't running. Start it, then try again."
                : "Choose a model at the top of the page, or pull one in Settings → Local AI.");
            return;
        }
        _input.Clear();
        _ = Ask(text);
    }

    async Task Ask(string text)
    {
        // What the model sees: the conversation so far (replies that failed before writing anything are left out).
        var chat = _chat; // you may switch chats while it writes; the reply stays with this one
        var history = chat.Messages.Where(m => m.Content.Length > 0).Select(m => new ChatTurn(m.Role, m.Content)).ToList();
        history.Add(new ChatTurn("user", text));
        chat.Messages.Add(new ChatMessage { Role = "user", Content = text });
        var reply = new ChatMessage { Role = "assistant", Model = _model };
        chat.Messages.Add(reply);
        chat.Updated = DateTime.Now;
        _live = reply;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        UpdateModelUi();
        Render();
        ScrollToEnd(force: true);
        _flush.Start();

        var model = _model;
        try
        {
            if (await ProjectTools.ForLocal("local:" + chat.Id, chat.References, ConfigService.Current.LocalAi.ContextSize) is { } background)
                history.Insert(0, new ChatTurn("system", background));
            var stats = await Task.Run(() => Ollama.Chat(model, history,
                t => { lock (_gate) _pendingText.Append(t); },
                t => { lock (_gate) _pendingThinking.Append(t); }, ct));
            FlushLive();
            reply.Tokens = stats.EvalCount;
            reply.TokensPerSecond = Math.Round(stats.TokensPerSecond, 1);
            reply.Seconds = Math.Round(stats.TotalNs / 1e9, 1);
            if (stats.DoneReason == "length") reply.Note = "Cut short: it reached the context size (Settings → Local AI).";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            FlushLive();
            reply.Note = "Stopped.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.IO.IOException
                                       or System.Text.Json.JsonException or InvalidOperationException)
        {
            FlushLive();
            reply.Note = "Error: " + (ex is TaskCanceledException ? "Ollama stopped answering." : ex.Message);
        }
        _flush.Stop();
        _cts.Dispose();
        _cts = null;
        _live = null;
        _liveSection = null;
        if (_chat == chat)
        {
            Render();
            ScrollToEnd(force: false);
        }
        UpdateModelUi();
        SaveChat(chat);
        _sessions.Refresh();
        await RefreshLoaded();
    }

    void StopReply() => _cts?.Cancel();

    /// <summary>Moves text that arrived from the worker into the reply and redraws just that reply.</summary>
    void FlushLive()
    {
        if (_live == null) return;
        lock (_gate)
        {
            if (_pendingText.Length == 0 && _pendingThinking.Length == 0) return;
            _live.Content += _pendingText.ToString();
            _live.Thinking += _pendingThinking.ToString();
            _pendingText.Clear();
            _pendingThinking.Clear();
        }
        bool atEnd = IsAtEnd();
        if (_liveSection != null)
        {
            _liveSection.Blocks.Clear();
            FillMessage(_liveSection, _live, live: true);
        }
        if (atEnd) ScrollToEnd(force: true);
    }

    /// <summary>Saves a chat unless it was deleted while its reply was being written.</summary>
    void SaveChat(Conversation c) { if (!_deleted.Contains(c.Id)) ChatStore.Save(c); }
    readonly HashSet<string> _deleted = new();

    /// <summary>The chat on screen, for the Sessions tab.</summary>
    public string SessionKey => "local:" + _chat.Id;

    void NewChat(WorkProject? project = null)
    {
        if (_cts != null) StopReply();
        SaveChat(_chat);
        _chat = new Conversation();
        if (project != null) WorkProjects.Move(SessionKey, project);
        Render();
        _input.Focus();
    }

    /// <summary>Shows another conversation to the model from now on in this chat.</summary>
    void Refer(string key)
    {
        if (!_chat.References.Contains(key)) _chat.References.Add(key);
        SaveChat(_chat);
        ShowRefs();
        _input.Focus();
    }

    /// <summary>The project and referenced conversations, above the message box.</summary>
    void ShowRefs()
    {
        _refs.Children.Clear();
        if (WorkProjects.Of(SessionKey) is { } p)
        {
            _refs.Children.Add(Chip("\uE8F4", p.Name, "This chat's project", null));
            foreach (var key in _chat.References.Where(k => WorkProjects.SameProject(SessionKey, k)).ToList())
                _refs.Children.Add(Chip("\uE71B", WorkProjects.NameOf(key, p.Sessions.First(s => s.Key == key).Title), "The model is shown this conversation (shortened to fit)",
                    () => { _chat.References.Remove(key); SaveChat(_chat); ShowRefs(); }));
            if (p.Sessions.Count(s => s.Key != SessionKey) > 0)
            {
                var add = Ui.IconButton("\uE710", "Refer to another session in this project", () => { });
                add.Width = add.Height = 26;
                add.Click += (_, _) =>
                {
                    var menu = new ContextMenu { PlacementTarget = add, Placement = PlacementMode.Top };
                    foreach (var s in p.Sessions.Where(s => s.Key != SessionKey))
                        menu.Items.Add(Ui.Item(WorkProjects.NameOf(s.Key, s.Title), () => Refer(s.Key), _chat.References.Contains(s.Key)));
                    menu.IsOpen = true;
                };
                _refs.Children.Add(add);
            }
        }
        _refs.Visibility = _refs.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    static Border Chip(string glyph, string text, string tip, Action? remove)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var g = Ui.Glyph(glyph, 11, "SubTextBrush");
        g.Margin = new Thickness(0, 0, 6, 0);
        g.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(g);
        var t = Ui.Text(text, 12.5);
        t.MaxWidth = 240;
        t.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(t);
        if (remove != null)
        {
            var x = Ui.IconButton("\uE711", "Stop showing it to the model", remove);
            x.Width = x.Height = 24;
            x.FontSize = 9;
            row.Children.Add(x);
        }
        var chip = new Border { Child = row, MinHeight = 26, Padding = new Thickness(10, 0, remove == null ? 10 : 2, 0), Margin = new Thickness(0, 0, 6, 0), ToolTip = tip };
        chip.SetResourceReference(Border.BackgroundProperty, "SurfaceAltBrush");
        chip.SetResourceReference(Border.CornerRadiusProperty, "RadiusSmall");
        return chip;
    }

    public void OpenChat(string id)
    {
        if (id == _chat.Id) return;
        _started = true;
        if (_cts != null) StopReply();
        if (ChatStore.Load(id) is not { } c) return;
        SaveChat(_chat);
        _chat = c;
        Render();
        ScrollToEnd(force: true);
    }

    // ---------- overlay ----------

    void ShowOverlay(string title, string text, string? action = null, Action? onAction = null)
    {
        _viewer.Visibility = Visibility.Collapsed;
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
        _viewer.Visibility = Visibility.Visible;
    }
}
