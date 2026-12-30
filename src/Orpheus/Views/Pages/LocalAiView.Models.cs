using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Orpheus.Helpers;
using Orpheus.LocalAi;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

/// <summary>Choosing, loading and unloading a model.</summary>
public sealed partial class LocalAiView
{
    // ---------- models ----------

    bool IsUncensored => _model.Length > 0 && LocalModels.IsUncensored(_model);

    void PickModel()
    {
        var s = ConfigService.Current.LocalAi;
        if (_models.Any(m => m.Name == _model)) return;
        _model = _models.Any(m => m.Name == s.LastModel) ? s.LastModel
            : LocalModels.DefaultFor(false, _models) ?? LocalModels.DefaultFor(true, _models) ?? (_models.Count == 0 ? s.LastModel : "");
    }

    void SetModel(string name)
    {
        _model = name;
        ConfigService.Current.LocalAi.LastModel = name;
        ConfigService.Save();
        UpdateModelUi();
    }

    void SwitchGroup(bool uncensored)
    {
        if (_model.Length > 0 && LocalModels.IsUncensored(_model) == uncensored) return;
        if (LocalModels.DefaultFor(uncensored, _models) is { } m) SetModel(m);
        else
        {
            UpdateModelUi();
            HubDialog.Alert(Window.GetWindow(this), uncensored ? "No uncensored models" : "No efficient models",
                "None are installed in Ollama. Pull one in Settings → Local AI.");
        }
    }

    void UpdateModelUi()
    {
        bool unc = IsUncensored;
        _efficientChip.IsChecked = _model.Length > 0 && !unc;
        _uncensoredChip.IsChecked = unc;
        _modelLabel.Text = _model.Length > 0 ? _model : "No model";
        _uncensoredBanner.Visibility = unc ? Visibility.Visible : Visibility.Collapsed;
        bool loaded = _loaded.Any(l => l.Name == _model);
        _loadButton.Content = _busyLoading ? (loaded ? "Unloading…" : "Loading…") : loaded ? "Unload" : "Load";
        _loadButton.ToolTip = loaded
            ? "Free its memory now (otherwise it leaves after the keep-alive time in Settings)"
            : "Load it into memory now, so the first reply starts quicker";
        _loadButton.IsEnabled = !_busyLoading && _model.Length > 0 && _ollamaError == null;
        _stop.IsEnabled = _cts != null;
        _sendGlyph.Text = _cts != null ? "\uE71A" : "\uE724";
        _send.ToolTip = _cts != null ? "Stop (Esc)" : "Send (Enter)";

        if (_ollamaError != null) { _status.Text = "Ollama isn't running"; return; }
        var free = LocalModels.FreeRam();
        var parts = new List<string>();
        if (_version.Length > 0) parts.Add("Ollama " + _version);
        var inRam = _loaded.Select(l => l.Name).ToList();
        parts.Add(inRam.Count == 0 ? "no model in memory" : "in memory: " + string.Join(", ", inRam));
        if (free > 0) parts.Add(LocalModels.Gb(free) + " free");
        _status.Text = string.Join(" · ", parts);
        _status.ToolTip = _status.Text; // it's cut short on narrow windows
    }

    async void ToggleLoaded()
    {
        if (_model.Length == 0) return;
        var name = _model;
        bool loaded = _loaded.Any(l => l.Name == name);
        _busyLoading = true;
        UpdateModelUi();
        // A big model takes a while to read from disk, so the header says which one and for how long.
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var doing = loaded ? $"Unloading {name}" : $"Loading {name} into memory";
        _status.Text = doing + "…";
        var second = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        second.Tick += (_, _) => _status.Text = $"{doing}, {clock.Elapsed.TotalSeconds:0} seconds so far";
        second.Start();
        try
        {
            if (loaded) await Ollama.Unload(name); else await Ollama.Load(name);
            _loaded = await Ollama.Loaded();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            HubDialog.Alert(Window.GetWindow(this), loaded ? "Couldn't unload it" : "Couldn't load it", ex.Message);
        }
        second.Stop();
        _busyLoading = false;
        UpdateModelUi();
    }

    void OpenModelMenu()
    {
        var menu = new ContextMenu { PlacementTarget = _modelButton, Placement = PlacementMode.Bottom, MaxHeight = 560 };
        if (_models.Count == 0)
            menu.Items.Add(new MenuItem { Header = _ollamaError != null ? "Ollama isn't running" : "No models installed", IsEnabled = false });
        var free = LocalModels.FreeRam();
        foreach (var unc in new[] { false, true })
        {
            var group = _models.Where(m => LocalModels.IsUncensored(m.Name) == unc).ToList();
            if (group.Count == 0) continue;
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = unc ? "Uncensored (abliterated)" : "Efficient", IsEnabled = false });
            foreach (var m in group) menu.Items.Add(ModelItem(m, free));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Ui.Item("Refresh the list", () => _ = RefreshModels()));
        menu.Items.Add(Ui.Item("Pull or remove models…", () => (Window.GetWindow(this) as MainWindow)?.Navigate("Settings:LocalAi")));
        menu.IsOpen = true;
    }

    MenuItem ModelItem(OllamaModel m, long free)
    {
        bool loaded = _loaded.Any(l => l.Name == m.Name);
        bool fits = LocalModels.Fits(m, free, loaded);
        var top = new DockPanel();
        var size = Ui.Text(LocalModels.Gb(m.Size) + (loaded ? " · in memory" : fits ? " · fits" : " · not enough free RAM"), 12, fits ? "SubTextBrush" : "WarningBrush");
        size.Margin = new Thickness(18, 0, 0, 0);
        DockPanel.SetDock(size, Dock.Right);
        top.Children.Add(size);
        top.Children.Add(Ui.Text(m.Name, 13.5, weight: m.Name == _model ? FontWeights.SemiBold : FontWeights.Normal));
        var note = Ui.Text(LocalModels.Note(m), 12, "SubTextBrush");
        note.MaxWidth = 440;
        note.TextWrapping = TextWrapping.Wrap;
        note.TextTrimming = TextTrimming.None;
        note.Margin = new Thickness(0, 2, 0, 0);
        var stack = new StackPanel { MinWidth = 380 };
        stack.Children.Add(top);
        stack.Children.Add(note);
        var item = new MenuItem { Header = stack, IsChecked = m.Name == _model, ToolTip = LocalModels.Note(m) };
        var name = m.Name;
        item.Click += (_, _) => SetModel(name);
        return item;
    }
}
