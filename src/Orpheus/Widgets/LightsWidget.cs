using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Orpheus.Helpers;
using Orpheus.Smart;

namespace Orpheus.Widgets;

/// <summary>
/// Calex / Smart Life (Tuya) bulbs on the home Wi-Fi: on/off, brightness and colour, controlled directly over the
/// network. The Tuya cloud is used once at setup to fetch each bulb's local key; keys and the project secret are
/// stored encrypted for this Windows account (DPAPI).
/// </summary>
public partial class LightsWidget : WidgetBase
{
    sealed record Saved(string Id, string Name, string Key, string Ip, double Ver);

    sealed class Light
    {
        public string Id = "", Name = "", Key = "", Ip = "";
        public double Ver;
        /// <summary>The stored key exactly as found, when it couldn't be decrypted: saved back until there's a new key.</summary>
        public string? Unreadable;
        public Dictionary<string, JsonElement> Dps = new();
        public bool Offline, Known;
        public DateTime TouchedAt;
        public readonly SemaphoreSlim Gate = new(1, 1);

        public CheckBox? Toggle;
        public Slider? Bright;
        public Ellipse? Dot;
        public TextBlock? Note;
        public FrameworkElement? Controls;
        public DispatcherTimer? Debounce;

        public TuyaDevice? Device => Ip.Length > 0 && Key.Length == 16 && Ver > 0 ? new TuyaDevice(Id, Key, Ip, Ver) : null;

        // Newer bulbs use data points 20–24, older ones 1–5.
        public bool V2 => Dps.ContainsKey("20") || !Dps.ContainsKey("1");
        public string DpSwitch => V2 ? "20" : "1";
        public string DpMode => V2 ? "21" : "2";
        public string DpBright => V2 ? "22" : "3";
        public string DpTemp => V2 ? "23" : "4";
        public string DpColour => V2 ? "24" : "5";

        public bool On => Dps.TryGetValue(DpSwitch, out var v) && v.ValueKind == JsonValueKind.True;
        public string Mode => Dps.TryGetValue(DpMode, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "white" : "white";

        double Num(string dp, double fallback) => Dps.TryGetValue(dp, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

        /// <summary>Colour as hue 0–360, saturation and value 0–1.</summary>
        public (double H, double S, double V)? Hsv
        {
            get
            {
                if (!Dps.TryGetValue(DpColour, out var v) || v.ValueKind != JsonValueKind.String) return null;
                var s = v.GetString() ?? "";
                int Hex(int at, int len) => int.Parse(s.AsSpan(at, len), NumberStyles.HexNumber);
                try
                {
                    if (V2 && s.Length >= 12) return (Hex(0, 4), Hex(4, 4) / 1000.0, Hex(8, 4) / 1000.0);
                    if (!V2 && s.Length >= 14) return (Hex(6, 4), Hex(10, 2) / 255.0, Hex(12, 2) / 255.0);
                }
                catch (FormatException) { }
                return null;
            }
        }

        public double Brightness => Mode == "colour" && Hsv is { } c ? c.V
            : V2 ? (Num(DpBright, 1000) - 10) / 990 : (Num(DpBright, 255) - 25) / 230;

        public double Temp => V2 ? Num(DpTemp, 500) / 1000 : Num(DpTemp, 128) / 255;

        public string ColourValue(double h, double s, double v)
        {
            if (V2) return $"{(int)Math.Round(h):x4}{(int)Math.Round(s * 1000):x4}{(int)Math.Round(v * 1000):x4}";
            var c = FromHsv(h, s, v);
            return $"{c.R:x2}{c.G:x2}{c.B:x2}{(int)Math.Round(h):x4}{(int)Math.Round(s * 255):x2}{(int)Math.Round(v * 255):x2}";
        }

        public object BrightValue(double b) => V2 ? (int)Math.Round(10 + b * 990) : (int)Math.Round(25 + b * 230);
        public object TempValue(double t) => V2 ? (int)Math.Round(t * 1000) : (int)Math.Round(t * 255);

        /// <summary>What the bulb looks like right now, for the little dot.</summary>
        public Color Shown
        {
            get
            {
                if (!On) return Color.FromRgb(0x60, 0x60, 0x68);
                if (Mode == "colour" && Hsv is { } c) return FromHsv(c.H, Math.Max(c.S, 0.15), 1);
                var warm = Color.FromRgb(255, 184, 110);
                var cool = Color.FromRgb(214, 228, 255);
                double t = Math.Clamp(Temp, 0, 1);
                return Color.FromRgb((byte)(warm.R + (cool.R - warm.R) * t), (byte)(warm.G + (cool.G - warm.G) * t), (byte)(warm.B + (cool.B - warm.B) * t));
            }
        }
    }

    static readonly (string Name, double? Temp, double Hue)[] Swatches =
    {
        ("Warm white", 0, 0), ("Daylight", 0.5, 0), ("Cool white", 1, 0),
        ("Red", null, 0), ("Orange", null, 28), ("Yellow", null, 52), ("Green", null, 120),
        ("Blue", null, 225), ("Purple", null, 272), ("Pink", null, 318),
    };

    // ---------- for the dashboard's Smart lights panel, which runs one of these with no window of its own ----------

    /// <summary>Something about the lights changed.</summary>
    internal event Action? Changed;
    internal Window? Host { get; init; }
    Window? Win => Host ?? Owner;

    static string Hex(Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";

    /// <summary>The lights as the page shows them: names and states, never keys or addresses.</summary>
    internal object Snapshot() => new
    {
        lights = _lights.Select(l => new
        {
            id = l.Id, name = l.Name, on = l.On, level = Math.Clamp((int)Math.Round(l.Brightness * 100), 1, 100), colour = Hex(l.Shown),
            ok = l.Device != null && !l.Offline,
            note = l.Ip.Length == 0 ? "Not on the Wi-Fi" : l.Key.Length != 16 ? "Key missing, set up again" : l.Offline ? "Not answering" : !l.Known ? "Connecting" : "",
        }),
        swatches = Swatches.Select(s => new
        {
            name = s.Name,
            colour = Hex(s.Temp is { } t ? Color.FromRgb((byte)(255 - 41 * t), (byte)(184 + 44 * t), (byte)(110 + 145 * t)) : FromHsv(s.Hue, 0.85, 1)),
        }),
    };

    /// <summary>A click on the panel. "power" 0/1, "level" 1-100, "colour" a swatch's number; id "" = every light.</summary>
    internal void Command(string id, string op, int value)
    {
        foreach (var l in _lights.Where(l => id.Length == 0 || l.Id == id).ToList())
            _ = op switch
            {
                "power" => SetPower(l, value != 0),
                "level" => SetBrightness(l, Math.Clamp(value, 1, 100) / 100.0),
                "colour" when value >= 0 && value < Swatches.Length => SetSwatch(l, Swatches[value].Temp, Swatches[value].Hue),
                _ => Task.CompletedTask,
            };
    }

    /// <summary>For Claude's lights tool: waits (a few seconds at most) until every bulb has said how it is, or hasn't answered.</summary>
    internal async Task Settle()
    {
        for (int i = 0; i < 40 && _lights.Any(l => l.Device != null && !l.Known && !l.Offline); i++) await Task.Delay(200);
    }

    internal IEnumerable<(string Id, string Name)> Names => _lights.Select(l => (l.Id, l.Name.Length > 0 ? l.Name : "Light"));
    internal static IEnumerable<string> ColourNames => Swatches.Select(s => s.Name);

    /// <summary>In words, for Claude. Never keys or addresses.</summary>
    internal string Describe() => string.Join("\n", _lights.Select(l => $"- {(l.Name.Length > 0 ? l.Name : "Light")}: " +
        (l.Device == null || l.Offline || !l.Known ? "not answering" : !l.On ? "off" : $"on, {Math.Clamp((int)Math.Round(l.Brightness * 100), 1, 100)}%, " +
            (l.Mode == "colour" ? $"coloured {Hex(l.Shown)}" : l.Temp < .34 ? "warm white" : l.Temp > .67 ? "cool white" : "daylight")))) + "\nColours it can be set to: " + string.Join(", ", ColourNames);

    /// <summary>How a bulb is set, to put it back later. Null if it isn't answering.</summary>
    internal JsonObject? State(string id)
    {
        if (_lights.FirstOrDefault(x => x.Id == id) is not { Known: true, Offline: false } l) return null;
        var o = new JsonObject();
        // The mode goes before the values that depend on it.
        foreach (var dp in new[] { l.DpMode, l.DpBright, l.DpTemp, l.DpColour, l.DpSwitch })
            if (l.Dps.TryGetValue(dp, out var v)) o[dp] = JsonNode.Parse(v.GetRawText());
        return o;
    }

    /// <summary>Changes one bulb and waits for it. Values as for <see cref="Command"/>. False if it didn't answer.</summary>
    internal async Task<bool> Change(string id, string op, int value)
    {
        if (_lights.FirstOrDefault(x => x.Id == id) is not { Device: not null } l) return false;
        await (op switch
        {
            "power" => SetPower(l, value != 0),
            "level" => SetBrightness(l, Math.Clamp(value, 1, 100) / 100.0),
            "colour" when value >= 0 && value < Swatches.Length => SetSwatch(l, Swatches[value].Temp, Swatches[value].Hue),
            _ => Task.CompletedTask,
        });
        return !l.Offline;
    }

    internal async Task<bool> PutState(string id, JsonObject state)
    {
        if (_lights.FirstOrDefault(x => x.Id == id) is not { Device: not null } l) return false;
        bool colour = (string?)state[l.DpMode] == "colour";
        var dps = new Dictionary<string, object>();
        foreach (var (k, v) in state)
            if (v != null && (colour ? k != l.DpBright && k != l.DpTemp : k != l.DpColour)) // setting the other mode's values would switch it over
                dps[k] = v.GetValueKind() switch { JsonValueKind.True => true, JsonValueKind.False => false, JsonValueKind.Number => v.GetValue<int>(), _ => v.ToString() };
        await ApplyAsync(l, dps);
        return !l.Offline;
    }

    internal void OpenSetup() => Setup();
    internal void OpenAdd() => AddByHand();
    internal void PollNow() { _lastDiscovery = default; PollAll(); }

    readonly List<Light> _lights = new();
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly CancellationTokenSource _life = new();
    DateTime _lastDiscovery;
    bool _updating, _discovering;

    public override void Initialize()
    {
        Load();
        _poll.Tick += (_, _) => PollAll();
        _poll.Start();
        Render();
        _ = StartAsync();
    }

    async Task StartAsync()
    {
        // Bulbs whose protocol version isn't known yet (typed-in IPs): work it out once.
        foreach (var l in _lights.Where(l => l.Ip.Length > 0 && l.Ver == 0).ToList())
            await DetectAsync(l);
        PollAll();
    }

    // ---------- storage ----------

    static readonly byte[] Entropy = "MyHub.Lights.v1"u8.ToArray(); // keeps the old name: saved light keys were encrypted with it

    internal static string Protect(string s) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), Entropy, DataProtectionScope.CurrentUser));

    internal static string? Unprotect(string s)
    {
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return null; }
    }

    void Load()
    {
        _lights.Clear();
        try
        {
            var saved = JsonSerializer.Deserialize<List<Saved>>(Get("lights", "[]")) ?? new();
            foreach (var s in saved)
            {
                var key = Unprotect(s.Key);
                _lights.Add(new Light { Id = s.Id, Name = s.Name, Key = key ?? "", Unreadable = key == null ? s.Key : null, Ip = s.Ip, Ver = s.Ver });
            }
        }
        catch (JsonException) { }
    }

    // Failing to decrypt can be temporary (Windows after a PIN or web sign-in), so never save an empty key over what's there.
    void Save() =>
        Set("lights", JsonSerializer.Serialize(_lights.Select(l =>
            new Saved(l.Id, l.Name, l.Key.Length == 0 && l.Unreadable is { } kept ? kept : Protect(l.Key), l.Ip, l.Ver))));

#if DEBUG
    /// <summary>Self-test: loads the saved lights, changes one's address and optionally its key, and saves.</summary>
    internal void TestResave(string addressedId, string ip, string? keyedId = null, string key = "")
    {
        Load();
        _lights.First(l => l.Id == addressedId).Ip = ip;
        if (keyedId != null) _lights.First(l => l.Id == keyedId).Key = key;
        Save();
    }
#endif

    // ---------- UI ----------

    void Render()
    {
        Changed?.Invoke();
        if (Host != null) return; // the dashboard draws them itself
        if (_lights.Count == 0)
        {
            Content = WidgetKit.Message("Control your Calex (Smart Life) lights from here, over your home Wi-Fi.", "Set up", Setup);
            return;
        }
        var stack = new StackPanel();
        foreach (var l in _lights)
        {
            stack.Children.Add(Row(l));
            Update(l);
        }
        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
    }

    FrameworkElement Row(Light l)
    {
        var box = new StackPanel { Margin = new Thickness(0, 2, 0, IsCompact ? 6 : 12) };

        var top = new DockPanel { LastChildFill = true };
        var toggle = new CheckBox { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = "On / off" };
        toggle.Checked += (_, _) => { if (!_updating) _ = SetPower(l, true); };
        toggle.Unchecked += (_, _) => { if (!_updating) _ = SetPower(l, false); };
        DockPanel.SetDock(toggle, Dock.Right);
        top.Children.Add(toggle);

        var dot = new Ellipse { Width = 12, Height = 12, Margin = new Thickness(0, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dot, Dock.Left);
        top.Children.Add(dot);

        var title = Ui.Text(l.Name.Length > 0 ? l.Name : "Light", 13.5, "TextBrush", FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        top.Children.Add(title);
        box.Children.Add(top);

        // Status on its own full-width line, so it isn't squeezed beside the switch.
        var note = Ui.Text("", 11, "SubTextBrush");
        note.TextWrapping = TextWrapping.Wrap;
        note.TextTrimming = TextTrimming.None;
        note.Margin = new Thickness(21, 1, 0, 0);
        note.Visibility = Visibility.Collapsed;
        box.Children.Add(note);

        l.Toggle = toggle;
        l.Dot = dot;
        l.Note = note;

        if (!IsCompact)
        {
            var controls = new StackPanel { Margin = new Thickness(21, 6, 0, 0) };

            var brightRow = new DockPanel();
            var sun = Ui.Glyph("", 12, "SubTextBrush");
            sun.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(sun, Dock.Left);
            brightRow.Children.Add(sun);
            var slider = new Slider { Minimum = 1, Maximum = 100, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Brightness" };
            l.Debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            l.Debounce.Tick += (_, _) => { l.Debounce.Stop(); _ = SetBrightness(l, slider.Value / 100); };
            slider.ValueChanged += (_, _) =>
            {
                if (_updating) return;
                l.TouchedAt = DateTime.Now;
                l.Debounce.Stop();
                l.Debounce.Start();
            };
            brightRow.Children.Add(slider);
            controls.Children.Add(brightRow);
            l.Bright = slider;

            // Whites on one row, colours on the next; scaled down only if the card is narrower still.
            var swatches = new StackPanel();
            var whites = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var colours = new StackPanel { Orientation = Orientation.Horizontal };
            swatches.Children.Add(whites);
            swatches.Children.Add(colours);
            foreach (var (name, temp, hue) in Swatches)
            {
                var fill = temp is { } t
                    ? Color.FromRgb((byte)(255 - 41 * t), (byte)(184 + 44 * t), (byte)(110 + 145 * t))
                    : FromHsv(hue, 0.85, 1);
                var sw = new Ellipse
                {
                    Width = 15, Height = 15, Margin = new Thickness(0, 0, 5, 0), Fill = WidgetKit.Frozen(fill),
                    Cursor = Cursors.Hand, ToolTip = name, StrokeThickness = 1,
                };
                sw.SetResourceReference(Shape.StrokeProperty, "LineBrush");
                sw.MouseLeftButtonUp += (_, e) => { e.Handled = true; _ = SetSwatch(l, temp, hue); };
                (temp != null ? whites : colours).Children.Add(sw);
            }
            controls.Children.Add(new Viewbox
            {
                Child = swatches, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly,
                HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0),
            });
            box.Children.Add(controls);
            l.Controls = controls;
        }
        return box;
    }

    void Update(Light l)
    {
        Changed?.Invoke();
        if (l.Toggle == null) return;
        _updating = true;
        try
        {
            bool reachable = l.Device != null && !l.Offline;
            l.Toggle.IsChecked = l.On;
            l.Toggle.IsEnabled = reachable;
            l.Dot!.Fill = WidgetKit.Frozen(l.Shown);
            if (l.Bright != null && !l.Bright.IsMouseCaptureWithin && DateTime.Now - l.TouchedAt > TimeSpan.FromSeconds(2))
                l.Bright.Value = Math.Clamp(Math.Round(l.Brightness * 100), 1, 100);
            if (l.Controls != null)
            {
                l.Controls.IsEnabled = reachable;
                l.Controls.Opacity = reachable && l.On ? 1 : 0.45;
            }

            string note = l.Ip.Length == 0 ? "Not on Wi-Fi · set its address"
                : l.Key.Length != 16 ? "Key missing · set up again"
                : l.Offline ? "Not answering"
                : !l.Known ? "Connecting…" : "";
            l.Note!.ToolTip = l.Ip.Length == 0 ? "Click to type the light's IP address."
                : l.Offline ? "Is it switched on at the wall? Click to check its IP address." : null;
            l.Note.Text = note;
            l.Note.Visibility = note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            l.Note.Cursor = l.Ip.Length == 0 || l.Offline ? Cursors.Hand : null;
            l.Note.MouseLeftButtonUp -= NoteClicked;
            if (l.Ip.Length == 0 || l.Offline) { l.Note.Tag = l; l.Note.MouseLeftButtonUp += NoteClicked; }
        }
        finally { _updating = false; }
    }

    void NoteClicked(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: Light l }) return;
        e.Handled = true;
        var ip = HubDialog.Prompt(Win, l.Name, "The light's IP address on your home network. You'll find it in your router's list of connected devices (often named after the bulb's chip, e.g. \"ESP\" or \"wlan0\").", l.Ip, "e.g. 192.168.1.42");
        if (string.IsNullOrWhiteSpace(ip)) return;
        if (!IPAddress.TryParse(ip.Trim(), out var addr) || addr.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            HubDialog.Alert(Win, l.Name, "That isn't an IPv4 address like 192.168.1.42.");
            return;
        }
        l.Ip = addr.ToString();
        l.Ver = 0;
        l.Known = false;
        l.Offline = false;
        Save();
        Update(l);
        _ = DetectAsync(l);
    }

    void Setup()
    {
        var dlg = new LightsSetupWindow(Get("cloudId") is { Length: > 0 } a ? Unprotect(a) ?? "" : "", Get("cloudSecret") is { Length: > 0 } b ? Unprotect(b) ?? "" : "")
        {
            Owner = Win,
        };
        if (dlg.ShowDialog() != true || dlg.Result is not { } found)
        {
            if (dlg.ManualRequested) AddByHand();
            return;
        }
        Set("cloudId", Protect(dlg.AccessId));
        Set("cloudSecret", Protect(dlg.Secret));
        var old = _lights.ToDictionary(l => l.Id);
        _lights.Clear();
        foreach (var f in found)
        {
            var l = new Light { Id = f.Id, Name = f.Name, Key = f.Key, Ip = f.Ip, Ver = f.Ver, Known = f.Dps != null };
            if (f.Dps != null) l.Dps = f.Dps;
            else if (old.TryGetValue(f.Id, out var o) && l.Ip.Length == 0) { l.Ip = o.Ip; l.Ver = o.Ver; }
            _lights.Add(l);
        }
        // Lights added by hand (or no longer in the Tuya account) stay; remove them from the menu if you want.
        foreach (var o in old.Values.Where(o => found.All(f => f.Id != o.Id))) _lights.Add(o);
        Save();
        Render();
        _ = StartAsync();
    }

    public override IEnumerable<FrameworkElement> GetMenuItems()
    {
        if (_lights.Count > 0)
        {
            yield return Ui.Item("All on", () => { foreach (var l in _lights) _ = SetPower(l, true); });
            yield return Ui.Item("All off", () => { foreach (var l in _lights) _ = SetPower(l, false); });
            yield return Ui.Item("Refresh", () => { _lastDiscovery = default; PollAll(); });
        }
        yield return Ui.Item(_lights.Count > 0 ? "Find lights again…" : "Set up…", Setup);
        yield return Ui.Item("Add a light by hand (no Tuya account)…", () => AddByHand());
        if (_lights.Count > 0)
        {
            var remove = new MenuItem { Header = "Remove a light" };
            foreach (var l in _lights.ToList())
                remove.Items.Add(Ui.Item(l.Name, () =>
                {
                    if (!HubDialog.Confirm(Win, $"Remove {l.Name}?", "Orpheus forgets this light and its key. The light itself isn't changed.", "Remove")) return;
                    _lights.Remove(l);
                    Save();
                    Render();
                }));
            yield return remove;
        }
    }

    /// <summary>
    /// For keys you got another way (tinytuya's wizard, an old export, a bulb on open firmware that kept its key):
    /// no Tuya account or cloud call needed. Missing addresses are found by listening on the Wi-Fi.
    /// </summary>
    async void AddByHand()
    {
        var name = new TextBox { Tag = "e.g. Living room" };
        var id = new TextBox { Tag = "Device ID, e.g. bf12ab34cd56ef78gh90ij" };
        var key = new TextBox { Tag = "16 characters" };
        var ip = new TextBox { Tag = "Leave blank to find it on your Wi-Fi" };
        var form = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var (label, box) in new (string, TextBox)[] { ("Name", name), ("Device ID", id), ("Local key", key), ("IP address (optional)", ip) })
        {
            var t = Ui.Text(label, 12.5, "SubTextBrush");
            t.Margin = new Thickness(0, 10, 0, 4);
            form.Children.Add(t);
            form.Children.Add(box);
        }
        var note = Ui.Text("The key is saved encrypted on this PC and only ever sent to the light itself.", 11.5, "SubTextBrush");
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 10, 0, 0);
        form.Children.Add(note);

        string? Check()
        {
            var i = id.Text.Trim();
            if (i.Length is < 10 or > 40 || !i.All(char.IsAsciiLetterOrDigit)) return "The device ID should be 10–40 letters and digits.";
            if (key.Text.Trim().Length != 16 || key.Text.Trim().Any(c => c < 0x21 || c > 0x7E)) return "The local key is exactly 16 characters (no spaces).";
            if (ip.Text.Trim().Length > 0 && (!System.Net.IPAddress.TryParse(ip.Text.Trim(), out var a) || a.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork))
                return "The IP address should look like 192.168.1.40 (or leave it blank).";
            if (_lights.Any(l => l.Id == i)) return "That light is already in the widget.";
            return null;
        }
        if (!HubDialog.Form(Win, "Add a light by hand", "For a light whose local key you already have.", form, "Add", Check)) return;

        var light = new Light
        {
            Id = id.Text.Trim(), Key = key.Text.Trim(), Ip = ip.Text.Trim(),
            Name = name.Text.Trim() is { Length: > 0 } n ? n : "Light " + (_lights.Count + 1),
        };
        _lights.Add(light);
        Save();
        Render();
        if (light.Ip.Length == 0)
        {
            try
            {
                var found = await TuyaDiscovery.ListenAsync(TimeSpan.FromSeconds(8), _life.Token);
                if (found.TryGetValue(light.Id, out var f)) { light.Ip = f.Ip; if (f.Version > 0) light.Ver = f.Version; Save(); }
            }
            catch (Exception) { }
        }
        if (light.Ip.Length > 0) await DetectAsync(light);
        else { light.Offline = true; Update(light); }
    }

    public override void OnSizeChanged() => Render();

    public override void Dispose()
    {
        _poll.Stop();
        _life.Cancel();
        foreach (var l in _lights) l.Debounce?.Stop();
    }

    internal static Color FromHsv(double h, double s, double v)
    {
        h = (h % 360 + 360) % 360 / 60;
        int i = (int)h % 6;
        double f = h - Math.Floor(h), p = v * (1 - s), q = v * (1 - f * s), t = v * (1 - (1 - f) * s);
        var (r, g, b) = i switch { 0 => (v, t, p), 1 => (q, v, p), 2 => (p, v, t), 3 => (p, q, v), 4 => (t, p, v), _ => (v, p, q) };
        return Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }
}
