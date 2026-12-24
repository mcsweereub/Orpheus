using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Orpheus.Helpers;
using Orpheus.Services;
using Orpheus.Smart;

namespace Orpheus.Widgets;

/// <summary>Setup: Tuya project keys → the lights and their local keys → where they are on the Wi-Fi.</summary>
sealed class LightsSetupWindow : Window
{
    public sealed record FoundLight(string Id, string Name, string Key, string Ip, double Ver, Dictionary<string, JsonElement>? Dps);

    // Tuya categories for lights: bulbs, strips, ceiling/fan/garden lights, dimmers.
    static readonly HashSet<string> LightCategories = new(StringComparer.OrdinalIgnoreCase) { "dj", "dd", "xdd", "fwd", "dc", "tgq", "fsd", "gyd", "sxd", "tyndj", "fwl", "jsq" };

    readonly TextBox _id, _secret;
    readonly TextBlock _status;
    readonly StackPanel _list;
    readonly Button _go;
    bool _done;

    public List<FoundLight>? Result { get; private set; }
    /// <summary>The user chose to type keys in by hand instead.</summary>
    public bool ManualRequested { get; private set; }
    public string AccessId => _id.Text.Trim();
    public string Secret => _secret.Text.Trim();

    public LightsSetupWindow(string id, string secret)
    {
        Title = "Set up lights";
        Width = 500;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(StyleProperty, "HubWindow");
        ThemeService.Attach(this);

        var root = new StackPanel { Margin = new Thickness(26, 22, 26, 22) };
        root.Children.Add(Ui.Text("Set up Calex lights", 18, weight: FontWeights.SemiBold));
        var intro = Ui.Text(
            "Orpheus controls your lights directly over your Wi-Fi. To do that it needs each light's key, which it fetches once from " +
            "your Tuya developer project. Paste the project's Access ID and Access Secret (Cloud → your project → Overview).",
            13, "SubTextBrush");
        intro.TextWrapping = TextWrapping.Wrap;
        intro.TextTrimming = TextTrimming.None;
        intro.Margin = new Thickness(0, 8, 0, 0);
        root.Children.Add(intro);

        var link = Ui.Text("Open the Tuya IoT Platform", 13, "AccentBrush");
        link.Cursor = Cursors.Hand;
        link.Margin = new Thickness(0, 8, 0, 0);
        link.MouseLeftButtonUp += (_, _) => Launcher.OpenWebPage("https://platform.tuya.com/cloud");
        root.Children.Add(link);
        var manual = Ui.Text("Already have the lights' keys? Add them by hand instead (no Tuya account)", 13, "AccentBrush");
        manual.Cursor = Cursors.Hand;
        manual.TextWrapping = TextWrapping.Wrap;
        manual.Margin = new Thickness(0, 6, 0, 0);
        manual.MouseLeftButtonUp += (_, _) => { ManualRequested = true; DialogResult = false; };
        root.Children.Add(manual);

        root.Children.Add(Label("Access ID / Client ID"));
        _id = new TextBox { Text = id, Tag = "e.g. 4k7x…" };
        root.Children.Add(_id);
        root.Children.Add(Label("Access Secret / Client Secret"));
        _secret = new TextBox { Text = secret, Tag = "32 characters" };
        root.Children.Add(_secret);

        var privacy = Ui.Text("These and the light keys are saved encrypted on this PC, and are only sent to Tuya.", 11.5, "SubTextBrush");
        privacy.TextWrapping = TextWrapping.Wrap;
        privacy.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(privacy);

        _status = Ui.Text("", 13, "SubTextBrush");
        _status.TextWrapping = TextWrapping.Wrap;
        _status.TextTrimming = TextTrimming.None;
        _status.Margin = new Thickness(0, 14, 0, 0);
        _status.Visibility = Visibility.Collapsed;
        root.Children.Add(_status);
        _list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        root.Children.Add(_list);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true, MinWidth = 90 });
        _go = new Button { Content = "Find my lights", IsDefault = true, MinWidth = 120, Margin = new Thickness(8, 0, 0, 0) };
        _go.SetResourceReference(StyleProperty, "AccentButton");
        _go.Click += async (_, _) => { if (_done) { DialogResult = true; return; } await FindAsync(); };
        buttons.Children.Add(_go);
        root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) => (_id.Text.Length == 0 ? _id : _secret).Focus();
    }

    static TextBlock Label(string text)
    {
        var t = Ui.Text(text, 12.5, "SubTextBrush");
        t.Margin = new Thickness(0, 14, 0, 6);
        return t;
    }

    void Status(string text)
    {
        _status.Text = text;
        _status.Visibility = Visibility.Visible;
    }

    async Task FindAsync()
    {
        if (AccessId.Length == 0 || Secret.Length == 0) { Status("Paste both the Access ID and the Access Secret."); return; }
        _go.IsEnabled = _id.IsEnabled = _secret.IsEnabled = false;
        _list.Children.Clear();
        try
        {
            Status("Asking Tuya for your lights…");
            var devices = await TuyaCloud.GetDevicesAsync(AccessId, Secret);
            var lights = devices.Where(d => LightCategories.Contains(d.Category)).ToList();
            if (lights.Count == 0) lights = devices; // unknown categories: show everything rather than nothing
            lights = lights.Where(d => d.LocalKey.Length == 16).ToList();
            if (lights.Count == 0) { Status("Tuya didn't return any lights with local keys."); return; }

            Status($"Found {lights.Count} light{(lights.Count == 1 ? "" : "s")}. Looking for them on your Wi-Fi… (Windows may ask whether to let Orpheus use your network: allow it on private networks.)");
            var onNet = await TuyaDiscovery.ListenAsync(TimeSpan.FromSeconds(8));

            Status("Checking each light…");
            var result = new List<FoundLight>();
            foreach (var d in lights)
            {
                string ip = onNet.TryGetValue(d.Id, out var f) ? f.Ip : "";
                double ver = f?.Version ?? 0;
                Dictionary<string, JsonElement>? dps = null;
                if (ip.Length > 0)
                {
                    // Discovery usually says the version; confirm it (and read the current state) by asking the light.
                    var r = await TuyaLocal.DetectAsync(d.Id, d.LocalKey, ip);
                    if (r is { } ok) { ver = ok.Version; dps = ok.Dps; }
                }
                result.Add(new FoundLight(d.Id, d.Name, d.LocalKey, ip, ver, dps));
                _list.Children.Add(Line(d.Name, ip.Length == 0 ? "not found on your Wi-Fi (you can type its address in the widget)"
                    : dps != null ? $"{ip} · connected" : $"{ip} · found, but didn't answer yet", dps != null));
            }
            Result = result;
            _done = true;
            _go.Content = "Done";
            Status(result.All(r => r.Dps != null) ? "All set." : "Saved. Lights that didn't connect can be retried from the widget.");
        }
        catch (TuyaCloudException ex) { Status(ex.Message); }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException) { Status("Couldn't reach Tuya: " + ex.Message); }
        finally
        {
            _go.IsEnabled = true;
            _id.IsEnabled = _secret.IsEnabled = !_done;
        }
    }

    static FrameworkElement Line(string name, string detail, bool ok)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
        sp.Children.Add(WidgetKit.Dot(ok ? WidgetKit.Up : WidgetKit.Amber));
        var t = Ui.Text("  " + name, 13, "TextBrush", FontWeights.SemiBold);
        sp.Children.Add(t);
        sp.Children.Add(Ui.Text("  " + detail, 12, "SubTextBrush"));
        return sp;
    }
}
