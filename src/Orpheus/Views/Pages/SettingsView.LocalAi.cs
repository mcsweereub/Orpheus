using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using Orpheus.Helpers;
using Orpheus.LocalAi;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

// Settings → Local AI: Ollama's address, default models, context size, keep-alive, starting Ollama, and pulling
// or removing models. Built in code into LocalAiPanel.
public partial class SettingsView
{
    TextBox _ollamaAddress = null!;
    TextBlock _ollamaStatus = null!;
    Controls.ChoiceButton _defaultEfficient = null!, _defaultUncensored = null!, _removeModel = null!;
    CheckBox _startOllama = null!, _think = null!, _continueChat = null!;
    WrapPanel _ctxPanel = null!, _keepPanel = null!;
    TextBox _pullName = null!;
    Button _pullButton = null!;
    ProgressBar _pullProgress = null!;
    TextBlock _pullStatus = null!;
    CancellationTokenSource? _pullCts;
    List<OllamaModel> _settingsModels = new();

    static readonly (int Value, string Label)[] ContextChoices = { (4096, "4k"), (8192, "8k"), (16384, "16k"), (32768, "32k") };
    static readonly (string Value, string Label)[] KeepChoices = { ("0", "Unload at once"), ("1m", "1 min"), ("5m", "5 min"), ("15m", "15 min"), ("1h", "1 hour") };

    static Models.LocalAiSettings L => ConfigService.Current.LocalAi;

    static DockPanel SettingRow(string label, UIElement content, double top = 0, bool alignTop = false)
    {
        var row = new DockPanel { Margin = new Thickness(0, top, 0, 10) };
        var t = Ui.Text(label, 14);
        t.Width = 190;
        t.VerticalAlignment = alignTop ? VerticalAlignment.Top : VerticalAlignment.Center;
        if (alignTop) t.Margin = new Thickness(0, 6, 0, 0);
        DockPanel.SetDock(t, Dock.Left);
        row.Children.Add(t);
        row.Children.Add(content);
        return row;
    }

    static TextBlock Hint(string text)
    {
        var t = Ui.Text(text, 12, "SubTextBrush");
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        return t;
    }

    void BuildLocalAi()
    {
        var p = LocalAiPanel;
        var intro = Hint("The Local AI page chats with models in Ollama on this PC. Nothing leaves the laptop (unless you pick your other PC's models under Link) and it uses no Claude usage. Efficient models are the official ones; uncensored (abliterated) ones had their refusals removed and are less accurate.");
        intro.FontSize = 12.5;
        intro.Margin = new Thickness(0, 0, 0, 14);
        p.Children.Add(intro);

        // Address and status
        _ollamaAddress = new TextBox { Width = 240, HorizontalAlignment = HorizontalAlignment.Left, Tag = "http://127.0.0.1:11434" };
        var saveAddr = new Button { Content = "Save", Margin = new Thickness(8, 0, 0, 0) };
        saveAddr.Click += (_, _) =>
        {
            var a = _ollamaAddress.Text.Trim();
            if (!Uri.TryCreate(a, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https"))
            {
                HubDialog.Alert(Window.GetWindow(this), "That isn't an address", "Use something like http://127.0.0.1:11434.");
                return;
            }
            L.Address = u.GetLeftPart(UriPartial.Authority);
            ConfigService.Save();
            LocalModels.NotifyChanged();
            RefreshLocalAi();
        };
        var startNow = new Button { Content = "Start Ollama", Margin = new Thickness(8, 0, 0, 0) };
        startNow.Click += async (_, _) =>
        {
            startNow.IsEnabled = false;
            _ollamaStatus.Text = "Starting…";
            var problem = await Ollama.EnsureRunning();
            startNow.IsEnabled = true;
            if (problem != null) _ollamaStatus.Text = problem;
            LocalModels.NotifyChanged();
            RefreshLocalAi();
        };
        var addrRow = new StackPanel { Orientation = Orientation.Horizontal };
        addrRow.Children.Add(_ollamaAddress);
        addrRow.Children.Add(saveAddr);
        addrRow.Children.Add(startNow);
        p.Children.Add(SettingRow("Ollama address", addrRow));
        _ollamaStatus = Ui.Text("", 12, "SubTextBrush");
        _ollamaStatus.Margin = new Thickness(190, -4, 0, 10);
        p.Children.Add(_ollamaStatus);
        _startOllama = new CheckBox { Content = "Start Ollama with Orpheus (if it isn't running)" };
        _startOllama.Click += (_, _) => { L.StartOllama = _startOllama.IsChecked == true; ConfigService.Save(); };
        p.Children.Add(_startOllama);

        // Default models
        _defaultEfficient = new Controls.ChoiceButton("None installed") { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        _defaultUncensored = new Controls.ChoiceButton("None installed") { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        _defaultEfficient.Picked += v => { L.DefaultEfficient = v; ConfigService.Save(); };
        _defaultUncensored.Picked += v => { L.DefaultUncensored = v; ConfigService.Save(); };
        p.Children.Add(SettingRow("Default efficient model", _defaultEfficient, 16));
        p.Children.Add(SettingRow("Default uncensored model", _defaultUncensored));

        // Context size and keep-alive
        _ctxPanel = new WrapPanel();
        foreach (var (value, label) in ContextChoices)
        {
            var v = value;
            var rb = new RadioButton { Content = label, GroupName = "LocalCtx", Tag = v, MinWidth = 52 };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) => { if (_loading) return; L.ContextSize = v; ConfigService.Save(); };
            _ctxPanel.Children.Add(rb);
        }
        var ctx = new StackPanel();
        ctx.Children.Add(_ctxPanel);
        ctx.Children.Add(Hint("How much of the chat the model can see at once (num_ctx, sent with every message). Bigger remembers more but uses more memory and slows the first reply."));
        p.Children.Add(SettingRow("Context size", ctx, 6, alignTop: true));

        _keepPanel = new WrapPanel();
        foreach (var (value, label) in KeepChoices)
        {
            var v = value;
            var rb = new RadioButton { Content = label, GroupName = "LocalKeep", Tag = v };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) => { if (_loading) return; L.KeepAlive = v; ConfigService.Save(); };
            _keepPanel.Children.Add(rb);
        }
        var keep = new StackPanel();
        keep.Children.Add(_keepPanel);
        keep.Children.Add(Hint("How long a model stays in memory after its last reply. Short keeps RAM free for everything else; longer makes the next reply start sooner."));
        p.Children.Add(SettingRow("Keep in memory", keep, 6, alignTop: true));

        _think = new CheckBox { Content = "Let models think before answering (better on hard questions, much slower on this PC)", Margin = new Thickness(0, 6, 0, 0) };
        _think.Click += (_, _) => { L.Think = _think.IsChecked == true; ConfigService.Save(); };
        p.Children.Add(_think);
        _continueChat = new CheckBox { Content = "Open the last chat when the page opens" };
        _continueChat.Click += (_, _) => { L.ContinueLast = _continueChat.IsChecked == true; ConfigService.Save(); };
        p.Children.Add(_continueChat);

        // Pull and remove
        var pullTitle = Ui.Text("Add or remove models", 14);
        pullTitle.Margin = new Thickness(0, 18, 0, 8);
        p.Children.Add(pullTitle);
        _pullName = new TextBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, Tag = "Model name, e.g. qwen3.5:9b" };
        _pullButton = new Button { Content = "Pull", Margin = new Thickness(8, 0, 0, 0), MinWidth = 70 };
        _pullButton.Click += (_, _) => PullModel();
        var pullRow = new StackPanel { Orientation = Orientation.Horizontal };
        pullRow.Children.Add(_pullName);
        pullRow.Children.Add(_pullButton);
        p.Children.Add(SettingRow("Pull a model", pullRow));
        _pullProgress = new ProgressBar { Height = 6, Maximum = 1, Margin = new Thickness(190, 0, 0, 6), MaxWidth = 380, HorizontalAlignment = HorizontalAlignment.Left, Width = 380, Visibility = Visibility.Collapsed };
        _pullProgress.Styled("HubProgress");
        p.Children.Add(_pullProgress);
        _pullStatus = Ui.Text("Names are as on ollama.com/library. Only pull from sources you trust.", 12, "SubTextBrush");
        _pullStatus.TextWrapping = TextWrapping.Wrap;
        _pullStatus.Margin = new Thickness(190, 0, 0, 10);
        p.Children.Add(_pullStatus);

        _removeModel = new Controls.ChoiceButton("No models installed") { Width = 300, HorizontalAlignment = HorizontalAlignment.Left };
        var remove = new Button { Content = "Remove…", Margin = new Thickness(8, 0, 0, 0) };
        remove.Click += (_, _) => RemoveModel();
        var removeRow = new StackPanel { Orientation = Orientation.Horizontal };
        removeRow.Children.Add(_removeModel);
        removeRow.Children.Add(remove);
        p.Children.Add(SettingRow("Remove a model", removeRow));
    }

    /// <summary>Scrolls to the Local AI section (from the Local AI page's settings button).</summary>
    public void ShowLocalAi() => Dispatcher.BeginInvoke(() =>
        LocalAiHeader.BringIntoView(new Rect(0, 0, 10, LocalAiPanel.ActualHeight + 60)), System.Windows.Threading.DispatcherPriority.Loaded);

    async void RefreshLocalAi()
    {
        var was = _loading;
        _loading = true;
        _ollamaAddress.Text = L.Address;
        _startOllama.IsChecked = L.StartOllama;
        _think.IsChecked = L.Think;
        _continueChat.IsChecked = L.ContinueLast;
        foreach (RadioButton rb in _ctxPanel.Children) rb.IsChecked = (int)rb.Tag == L.ContextSize;
        foreach (RadioButton rb in _keepPanel.Children) rb.IsChecked = (string)rb.Tag == L.KeepAlive;
        FillModelCombos();
        _loading = was;

        try
        {
            var ver = await Ollama.Version();
            _settingsModels = await Ollama.Tags();
            _ollamaStatus.Text = $"Ollama {ver} is running · {_settingsModels.Count} model{(_settingsModels.Count == 1 ? "" : "s")} · {LocalModels.Gb(LocalModels.FreeRam())} free";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            _settingsModels = new();
            _ollamaStatus.Text = "Not running at this address" + (Ollama.FindExe() == null ? " (Ollama isn't installed: get it from ollama.com)." : ".");
        }
        _loading = true;
        FillModelCombos();
        _loading = was;
    }

    void FillModelCombos()
    {
        void Fill(Controls.ChoiceButton box, bool uncensored, string current)
        {
            var names = _settingsModels.Where(m => LocalModels.IsUncensored(m.Name) == uncensored).Select(m => m.Name).ToList();
            if (current.Length > 0 && !names.Contains(current)) names.Insert(0, current);
            box.SetOptions(names.Select(n => _settingsModels.FirstOrDefault(x => x.Name == n) is { } m
                ? ($"{n}  ({LocalModels.Gb(m.Size)})", n) : ($"{n}  (not installed)", n)), current);
        }
        Fill(_defaultEfficient, false, L.DefaultEfficient);
        Fill(_defaultUncensored, true, L.DefaultUncensored);
        var keep = _settingsModels.Any(m => m.Name == _removeModel.Value) ? _removeModel.Value : _settingsModels.FirstOrDefault()?.Name ?? "";
        _removeModel.SetOptions(_settingsModels.Select(m => ($"{m.Name}  ({LocalModels.Gb(m.Size)})", m.Name)), keep);
    }

    async void PullModel()
    {
        if (_pullCts != null) { _pullCts.Cancel(); return; }
        var name = _pullName.Text.Trim();
        if (!Ollama.IsValidName(name))
        {
            _pullStatus.Text = "Type a model name such as qwen3.5:9b or huihui_ai/qwen3.5-abliterated:9b.";
            return;
        }
        _pullCts = new CancellationTokenSource();
        _pullButton.Content = "Cancel";
        _pullProgress.Visibility = Visibility.Visible;
        _pullProgress.IsIndeterminate = true;
        _pullStatus.Text = "Starting…";
        var ui = Dispatcher;
        try
        {
            var ct = _pullCts.Token;
            await Task.Run(() => Ollama.Pull(name, (status, fraction) => ui.BeginInvoke(() =>
            {
                _pullProgress.IsIndeterminate = fraction < 0;
                if (fraction >= 0) _pullProgress.Value = fraction;
                _pullStatus.Text = fraction >= 0 ? $"{status} · {fraction:P0}" : status;
            }), ct));
            _pullStatus.Text = $"{name} is ready.";
            LocalModels.NotifyChanged();
        }
        catch (OperationCanceledException) { _pullStatus.Text = "Cancelled. Pulling it again carries on where it stopped."; }
        catch (Exception ex) when (ex is HttpRequestException or System.IO.IOException or InvalidOperationException)
        {
            _pullStatus.Text = "Couldn't pull it: " + ex.Message;
        }
        _pullCts.Dispose();
        _pullCts = null;
        _pullButton.Content = "Pull";
        _pullProgress.Visibility = Visibility.Collapsed;
        RefreshLocalAi();
    }

    async void RemoveModel()
    {
        var name = _removeModel.Value;
        if (name.Length == 0 || _settingsModels.All(m => m.Name != name)) return;
        if (!HubDialog.Confirm(Window.GetWindow(this), $"Remove {name}?", "It's deleted from Ollama on this PC. You can pull it again later (a fresh download).", "Remove")) return;
        try
        {
            await Ollama.Delete(name);
            LocalModels.NotifyChanged();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            HubDialog.Alert(Window.GetWindow(this), "Couldn't remove it", ex.Message);
        }
        RefreshLocalAi();
    }
}
