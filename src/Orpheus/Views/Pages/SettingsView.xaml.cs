using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using Orpheus.Helpers;
using Orpheus.Interop;
using Orpheus.Models;
using Orpheus.Modules;
using Orpheus.Services;
using Orpheus.Widgets;

namespace Orpheus.Views.Pages;

public partial class SettingsView : UserControl
{
    static readonly (string Key, string Label)[] ColorFields =
    {
        ("Accent", "Accent"),
        ("Accent2", "Second accent"),
        ("Background", "Background"),
        ("Surface", "Cards & sidebar"),
        ("SurfaceAlt", "Buttons & inputs"),
        ("Line", "Borders"),
        ("Text", "Text"),
        ("SubText", "Secondary text"),
        ("Chart1", "Graph colour 1"),
        ("Chart2", "Graph colour 2"),
        ("Chart3", "Graph colour 3"),
    };

    static readonly string[] AccentColors =
    {
        "#7C8CFF", "#3D63F2", "#38BDF8", "#2DD4BF", "#4FD18B", "#A3E635",
        "#FACC15", "#FF8A5C", "#F43F5E", "#E0517A", "#B57CFF", "#E5E5E5",
    };

    /// <summary>The colours that may be left to Orpheus (empty = worked out), and the brush each ends up as.</summary>
    static readonly Dictionary<string, string> AutoColors = new()
    {
        ["Accent2"] = "Accent2Brush", ["Accent3"] = "Accent3Brush", ["Chart1"] = "Chart1Brush", ["Chart2"] = "Chart2Brush", ["Chart3"] = "Chart3Brush",
    };

    /// <summary>Windows fonts offered next to Orpheus's own.</summary>
    static readonly string[] WindowsFonts = { "Segoe UI Variable Text", "Segoe UI", "Bahnschrift", "Cascadia Mono", "Consolas" };

    /// <summary>Titles, text and numbers: the setting each changes, and what it's for.</summary>
    static readonly (string Key, string Label)[] FontRoleList =
    {
        ("HeadingFont", "Titles and headers"), ("FontFamily", "Text"), ("NumberFont", "Numbers and code"),
    };

    readonly Dictionary<string, (TextBox Box, Border Swatch)> _colorRows = new();
    readonly Dictionary<string, TextBlock> _autoTags = new();
    bool _loading = true; // sliders fire ValueChanged while XAML loads; ignore until LoadValues finishes

    static ThemeSettings T => ConfigService.Current.Theme;

    public SettingsView()
    {
        InitializeComponent();
        BuildColorRows();
        BuildAccentPalette();
        BuildFocal();
        BuildFonts();
        BuildStartPage();
        BuildIdleAndBackupChoices();
        BuildLocalAi();
        BuildLink();
        IsVisibleChanged += (_, _) => { if (IsVisible) { ShowHeroes(); ShowVoice(); } }; // it may have been dragged since
        LoadValues();
        _healthTimer.Tick += (_, _) => BuildHealth();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
            {
                RefreshShortcutStatus(); BuildModulesList(); RefreshClaude();
                BuildHealth(); BuildNotifications(); RefreshUsage(); RefreshBackup(); RefreshNotes(); RefreshLocalAi(); RefreshLink();
                _healthTimer.Start();
            }
            else _healthTimer.Stop();
        };
        ModuleManager.ModulesChanged += BuildModulesList;
        BackupService.Changed += () => Dispatcher.BeginInvoke(RefreshBackup);
    }

    readonly System.Windows.Threading.DispatcherTimer _healthTimer = new() { Interval = TimeSpan.FromSeconds(5) };

    // ---------------- building ----------------

    void BuildColorRows()
    {
        foreach (var (key, label) in ColorFields)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var lbl = Ui.Text(label, 14);
            lbl.Width = 190;
            lbl.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(lbl);

            var swatch = new Border
            {
                Width = 34, Height = 34, CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand, ToolTip = "Pick a colour",
            };
            swatch.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            row.Children.Add(swatch);

            var box = new TextBox { Width = 110, Margin = new Thickness(10, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            row.Children.Add(box);

            var k = key;
            swatch.MouseLeftButtonUp += (_, _) =>
            {
                var current = ThemeService.ParseColor(GetColor(k), Colors.Gray);
                if (ColorPicker.Pick(Window.GetWindow(this), current) is { } c) box.Text = ThemeService.ToHex(c);
            };
            var auto = Ui.Text("Auto", 13, "SubTextBrush");
            auto.Margin = new Thickness(12, 0, 0, 0);
            auto.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(auto);
            _autoTags[key] = auto;
            box.TextChanged += (_, _) =>
            {
                if (_loading) return;
                if (AutoColors.ContainsKey(k) && string.IsNullOrWhiteSpace(box.Text)) { SetColor(k, null); return; }
                if (!ThemeService.TryParseColor(box.Text, out var c)) return;
                swatch.Background = new SolidColorBrush(c);
                SetColor(k, ThemeService.ToHex(c));
            };

            _colorRows[key] = (box, swatch);
            ColorRows.Children.Add(row);
        }
    }

    void BuildAccentPalette()
    {
        foreach (var hex in AccentColors)
        {
            var dot = new Border
            {
                Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Margin = new Thickness(0, 0, 10, 0),
                Background = new SolidColorBrush(ThemeService.ParseColor(hex, Colors.Gray)),
                Cursor = Cursors.Hand, ToolTip = hex,
            };
            var h = hex;
            dot.MouseLeftButtonUp += (_, _) => _colorRows["Accent"].Box.Text = h;
            AccentPalette.Children.Add(dot);
        }
    }

    void BuildFonts()
    {
        foreach (var (key, label) in FontRoleList)
        {
            var head = Ui.Text(label, 13, "SubTextBrush");
            head.Margin = new Thickness(0, 8, 0, 8);
            FontRoles.Children.Add(head);
            var chips = new WrapPanel();
            // Numbers need fixed-width digits, so that row only offers mono fonts.
            var names = HubFonts.All.Where(f => key != "NumberFont" || f.Mono).Select(f => f.Name)
                .Concat(key == "NumberFont" ? new[] { "Cascadia Mono", "Consolas" } : WindowsFonts);
            foreach (var name in names)
            {
                var rb = new RadioButton
                {
                    Content = name == "Segoe UI Variable Text" ? "Segoe UI Variable" : name, Tag = name, GroupName = key,
                    FontFamily = HubFonts.Family(name, ThemePresets.WindowsFont),
                };
                rb.Styled("ChipButton");
                rb.Checked += (_, _) => { if (!_loading) SetFont(key, name); };
                chips.Children.Add(rb);
            }
            var other = new Button { Content = "Installed font…", Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 4, 12, 4), FontSize = 13 };
            other.Click += (_, _) =>
            {
                var typed = HubDialog.Prompt(Window.GetWindow(this), "Use an installed font", $"The name of a font on this PC, for {label.ToLowerInvariant()}.", "", "e.g. Bahnschrift")?.Trim();
                if (string.IsNullOrEmpty(typed)) return;
                var known = HubFonts.Find(typed)?.Name ?? Fonts.SystemFontFamilies.FirstOrDefault(f => string.Equals(f.Source, typed, StringComparison.OrdinalIgnoreCase))?.Source;
                if (known == null) { HubDialog.Alert(Window.GetWindow(this), "Font not found", $"There's no font called \"{typed}\" on this PC. Check its name in Windows Settings → Personalisation → Fonts."); return; }
                SetFont(key, known);
            };
            chips.Children.Add(other);
            _fontChips[key] = chips;
            FontRoles.Children.Add(chips);
        }
        foreach (var (key, label) in new[] { ("none", "None") }.Concat(Controls.Backgrounds.BackgroundEffects.All.Select(e => (e.Key, e.Label))))
        {
            var mode = key;
            var rb = new RadioButton { Content = label, GroupName = "BgEffect", Tag = key };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                T.BackgroundEffect = mode;
                EffectStrengthRow.IsEnabled = mode != "none";
                ApplyTheme();
            };
            EffectPanel.Children.Add(rb);
        }
    }

    readonly Dictionary<string, WrapPanel> _fontChips = new();

    void SetFont(string key, string name)
    {
        typeof(ThemeSettings).GetProperty(key)!.SetValue(T, name);
        ApplyTheme();
        ShowFonts();
    }

    void FontsToggle_Click(object sender, RoutedEventArgs e)
    {
        bool open = FontRoles.Visibility != Visibility.Visible;
        FontRoles.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        FontsToggle.Content = open ? "Hide the separate fonts" : "Choose each font yourself";
    }

    /// <summary>Font sets as small specimens (each drawn in its own fonts), and which chips are on.</summary>
    void ShowFonts()
    {
        PairingPanel.Children.Clear();
        foreach (var p in HubFonts.Pairings)
        {
            bool on = HubFonts.Heading(T) == p.Heading && T.FontFamily == p.Text && HubFonts.Numbers(T) == p.Numbers;
            TextBlock Sample(string text, string font, double size, string brush, FontWeight weight)
            {
                var t = Ui.Text(text, size, brush);
                t.FontFamily = HubFonts.Family(font, ThemePresets.WindowsFont);
                t.FontWeight = weight;
                return t;
            }
            var s = new StackPanel { Width = 176 };
            s.Children.Add(Sample(p.Name, p.Heading, 18, "TextBrush", FontWeights.SemiBold));
            s.Children.Add(Sample(p.Note, p.Text, 12, "SubTextBrush", FontWeights.Normal));
            s.Children.Add(Sample("12:45  £1,280.50", p.Numbers, 13, "Text2Brush", FontWeights.Normal));
            ((FrameworkElement)s.Children[1]).Margin = new Thickness(0, 4, 0, 6);
            var card = new Border { Child = s, Padding = new Thickness(12), CornerRadius = new CornerRadius(10) };
            card.SetResourceReference(Border.BackgroundProperty, "BgBrush");
            var b = new Button
            {
                Content = card, Padding = new Thickness(0), Margin = new Thickness(0, 0, 12, 12), BorderThickness = new Thickness(on ? 2 : 1),
                ToolTip = $"Titles: {p.Heading}\nText: {p.Text}\nNumbers: {p.Numbers}",
            };
            System.Windows.Automation.AutomationProperties.SetName(b, $"{p.Name} fonts{(on ? ", selected" : "")}");
            b.Styled("CardButton");
            if (on) b.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
            b.Click += (_, _) =>
            {
                T.HeadingFont = p.Heading; T.FontFamily = p.Text; T.NumberFont = p.Numbers;
                ApplyTheme();
                ShowFonts();
            };
            PairingPanel.Children.Add(b);
        }
        bool was = _loading;
        _loading = true;
        foreach (var (key, chips) in _fontChips)
        {
            var now = key switch { "HeadingFont" => HubFonts.Heading(T), "NumberFont" => HubFonts.Numbers(T), _ => T.FontFamily };
            foreach (var rb in chips.Children.OfType<RadioButton>()) rb.IsChecked = string.Equals(rb.Tag as string, now, StringComparison.OrdinalIgnoreCase);
        }
        _loading = was;
    }

    void EffectSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || EffectValue == null) return;
        T.BackgroundEffectStrength = Math.Round(e.NewValue, 2);
        EffectValue.Text = $"{T.BackgroundEffectStrength:P0}";
        ApplyTheme();
    }

    void BuildStartPage()
    {
        foreach (var p in new[] { "Dashboard", "Today", "Widgets", "Apps" })
        {
            var page = p;
            var rb = new RadioButton { Content = p, GroupName = "StartPage", Tag = p };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                ConfigService.Current.StartPage = page;
                ConfigService.Save();
            };
            StartPagePanel.Children.Add(rb);
        }
        for (int n = 3; n <= 8; n++)
        {
            int cols = n;
            var rb = new RadioButton { Content = n.ToString(), GroupName = "DashCols", Tag = n, MinWidth = 44 };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                ConfigService.Current.DashboardColumns = cols;
                ConfigService.Save();
                (Window.GetWindow(this) as MainWindow)?.Dashboard.ApplyColumns();
            };
            ColumnsPanel.Children.Add(rb);
        }
        foreach (var (label, max) in new[] { ("Compact", 1.0), ("Medium", 1.25), ("Large", 1.5), ("Fill the screen", 2.2) })
        {
            var rb = new RadioButton { Content = label, GroupName = "WidgetSize", Tag = max, MinWidth = 44 };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                ConfigService.Current.DashboardMaxScale = max;
                ConfigService.Save();
                (Window.GetWindow(this) as MainWindow)?.Dashboard.ApplyColumns();
            };
            WidgetSizePanel.Children.Add(rb);
        }
        foreach (var (label, share) in new[] { ("None", 0.0), ("Small", 0.05), ("Medium", 0.1), ("Large", 0.15), ("Extra large", 0.22) })
        {
            var rb = new RadioButton { Content = label, GroupName = "SideSpace", Tag = share, MinWidth = 44 };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                ConfigService.Current.DashboardSideSpace = share;
                ConfigService.Save();
                (Window.GetWindow(this) as MainWindow)?.Dashboard.ApplySideSpace();
            };
            SideSpacePanel.Children.Add(rb);
        }
    }

    void BuildPresets()
    {
        PresetPanel.Children.Clear();
        foreach (var preset in ThemePresets.All) PresetPanel.Children.Add(PresetCard(preset, false));
        foreach (var custom in ConfigService.Current.CustomThemes) PresetPanel.Children.Add(PresetCard(custom, true));
    }

    FrameworkElement PresetCard(ThemeSettings p, bool custom)
    {
        Brush Br(string hex) => new SolidColorBrush(ThemeService.ParseColor(hex, Colors.Gray));
        static Brush AccentBlend(ThemeSettings p)
        {
            var a = ThemeService.ParseColor(p.Accent, Colors.Gray);
            return new LinearGradientBrush(a, ThemeService.ParseColor(p.Accent2, ChartColors.SecondAccent(a,
                ThemeService.Luminance(ThemeService.ParseColor(p.Background, Colors.Black)) > 0.5)), 0);
        }
        bool selected = string.Equals(T.Name, p.Name, StringComparison.OrdinalIgnoreCase);

        var inner = new Grid();
        inner.Children.Add(new Border
        {
            Width = 54, Height = 34, CornerRadius = new CornerRadius(6), Background = Br(p.Surface),
            BorderBrush = Br(p.Line), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Child = new Border { Width = 26, Height = 6, CornerRadius = new CornerRadius(3), Background = AccentBlend(p), Margin = new Thickness(7, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top },
        });
        inner.Children.Add(new TextBlock
        {
            Text = p.Name, Foreground = Br(p.Text), FontFamily = HubFonts.Family(custom ? HubFonts.Heading(p) : HubFonts.Heading(T), ThemePresets.WindowsFont), FontWeight = FontWeights.SemiBold, FontSize = 13.5,
            VerticalAlignment = VerticalAlignment.Bottom, TextTrimming = TextTrimming.CharacterEllipsis,
        });

        var card = new Border
        {
            Width = 150, Height = 88, CornerRadius = new CornerRadius(12), Background = Br(p.Background),
            Padding = new Thickness(12), Child = inner,
        };
        var b = new Button
        {
            Content = card, Padding = new Thickness(0), Margin = new Thickness(0, 0, 12, 12),
            BorderThickness = new Thickness(selected ? 2.5 : 1), ToolTip = custom ? $"{p.Name} (saved theme)" : p.Name,
        };
        b.Styled("CardButton");
        if (selected) b.SetResourceReference(Control.BorderBrushProperty, "AccentBrush");
        b.Click += (_, _) =>
        {
            if (custom)
            {
                var keepImage = T.BackgroundImage;
                var keepImageOpacity = T.BackgroundImageOpacity;
                ConfigService.Current.Theme = p.Clone();
                if (string.IsNullOrEmpty(ConfigService.Current.Theme.BackgroundImage))
                {
                    ConfigService.Current.Theme.BackgroundImage = keepImage;
                    ConfigService.Current.Theme.BackgroundImageOpacity = keepImageOpacity;
                }
            }
            else
            {
                T.CopyColorsFrom(p);
                T.CornerRadius = p.CornerRadius; // fonts stay as you chose them
            }
            ApplyTheme();
            LoadValues();
        };

        if (custom)
        {
            var cm = new ContextMenu();
            cm.Items.Add(Ui.Item("Delete theme", () =>
            {
                ConfigService.Current.CustomThemes.Remove(p);
                ConfigService.Save();
                BuildPresets();
            }));
            b.ContextMenu = cm;
        }
        return b;
    }

    // ---------------- values ----------------

    public void LoadValues()
    {
        _loading = true;
        try
        {
            var c = ConfigService.Current;
            BuildPresets();
            ShowColors();
            ShowHeroes();
            ShowVoice();

            RadiusSlider.Value = T.CornerRadius;
            RadiusValue.Text = $"{T.CornerRadius:0}";
            BgOpacitySlider.Value = T.BackgroundImageOpacity;
            BgOpacityValue.Text = $"{T.BackgroundImageOpacity:P0}";
            EffectSlider.Value = T.BackgroundEffectStrength;
            EffectValue.Text = $"{T.BackgroundEffectStrength:P0}";
            foreach (RadioButton rb in EffectPanel.Children)
                rb.IsChecked = (rb.Tag as string) == (T.BackgroundEffect ?? "none");
            EffectStrengthRow.IsEnabled = T.BackgroundEffect is { } fx && fx != "none";
            BgName.Text = string.IsNullOrEmpty(T.BackgroundImage) ? "None" : Path.GetFileName(T.BackgroundImage);

            ShowFonts();
            foreach (RadioButton rb in StartPagePanel.Children)
                rb.IsChecked = (rb.Tag as string) == c.StartPage;
            foreach (RadioButton rb in ColumnsPanel.Children)
                rb.IsChecked = (int)rb.Tag == c.DashboardColumns;
            foreach (RadioButton rb in WidgetSizePanel.Children)
                rb.IsChecked = Math.Abs((double)rb.Tag - c.DashboardMaxScale) < 0.01;
            foreach (RadioButton rb in SideSpacePanel.Children)
                rb.IsChecked = Math.Abs((double)rb.Tag - c.DashboardSideSpace) < 0.01;

            NameBox.Text = c.DisplayName;
            MinimizeBox.IsChecked = c.MinimizeOnLaunch;
            HotkeyBox.IsChecked = c.HotkeyEnabled;
            RefreshShortcutStatus();

            DataPath.Text = "Settings are stored in " + ConfigService.FilePath;
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            AboutText.Text = $"Orpheus {v?.ToString(3)} · Ctrl+F search apps · Ctrl+N add app · Ctrl+1 to 8 switch pages";
        }
        finally { _loading = false; }
    }

    void RefreshShortcutStatus()
    {
        bool sm = ShortcutService.Exists(ShortcutService.StartMenuLink);
        StartMenuStatus.Text = sm ? "Orpheus is in your Start Menu." : "Not in the Start Menu yet.";
        StartMenuButton.Content = sm ? "Remove from Start Menu" : "Add to Start Menu";

        bool dt = ShortcutService.Exists(ShortcutService.DesktopLink);
        DesktopStatus.Text = dt ? "There's an Orpheus shortcut on your desktop." : "No desktop shortcut.";
        DesktopButton.Content = dt ? "Remove desktop shortcut" : "Add desktop shortcut";

        StartupBox.IsChecked = ShortcutService.Exists(ShortcutService.StartupLink);

        ExeHint.Text = ShortcutService.IsDevBuild
            ? $"You're running a development build ({ShortcutService.ExePath}). Run install.ps1 to install Orpheus permanently; it adds the Start Menu entry for you."
            : $"Shortcuts open {ShortcutService.ExePath}";
    }

    /// <summary>The colour in use: the saved one, or what Orpheus worked out for one left on Auto.</summary>
    static string GetColor(string key) =>
        typeof(ThemeSettings).GetProperty(key)?.GetValue(T) as string
        ?? (AutoColors.TryGetValue(key, out var brush) && ThemeService.Brush(brush) is SolidColorBrush b ? ThemeService.ToHex(b.Color) : "#808080");

    /// <summary>Fills in the colour rows; the one being typed in is left alone.</summary>
    void ShowColors(string? except = null)
    {
        bool was = _loading;
        _loading = true;
        foreach (var (key, (box, swatch)) in _colorRows)
        {
            bool auto = AutoColors.ContainsKey(key) && typeof(ThemeSettings).GetProperty(key)?.GetValue(T) == null;
            _autoTags[key].Visibility = auto ? Visibility.Visible : Visibility.Collapsed;
            swatch.Background = new SolidColorBrush(ThemeService.ParseColor(GetColor(key), Colors.Gray));
            if (key != except) box.Text = auto ? "" : GetColor(key);
        }
        ShowFocal();
        _loading = was;
    }

    void SetColor(string key, string? hex)
    {
        if (hex == null ? typeof(ThemeSettings).GetProperty(key)?.GetValue(T) == null : string.Equals(GetColor(key), hex, StringComparison.OrdinalIgnoreCase)) return;
        typeof(ThemeSettings).GetProperty(key)?.SetValue(T, hex);
        // The finer roles of a scheme were tuned to its base colours; once those change, let Orpheus work them out again.
        if (key is "Background" or "Surface" or "SurfaceAlt" or "Line") { T.Hover = T.Track = T.LineStrong = null; }
        if (key is "Text" or "SubText") { T.Text2 = T.Faint = null; }
        if (key is "Background") { T.Warning = T.Success = T.Danger = null; }
        // New accents: the text on them and the graph colours follow.
        if (key is "Accent" or "Accent2") { T.OnAccent = null; T.Chart1 = T.Chart2 = T.Chart3 = null; }
        if (!T.Name.EndsWith("(custom)")) T.Name = "Custom";
        ApplyTheme();
        BuildPresets();
        ShowColors(except: key);
    }

    static void ApplyTheme()
    {
        ThemeService.Apply(T);
        ConfigService.SaveSoon();
    }

    // ---------------- handlers ----------------

    void RadiusSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || RadiusValue == null) return;
        T.CornerRadius = Math.Round(e.NewValue);
        RadiusValue.Text = $"{T.CornerRadius:0}";
        ApplyTheme();
    }

    void BgOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || BgOpacityValue == null) return;
        T.BackgroundImageOpacity = Math.Round(e.NewValue, 2);
        BgOpacityValue.Text = $"{T.BackgroundImageOpacity:P0}";
        ApplyTheme();
    }

    void ChooseBg_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "Choose a background image", Filter = "Images|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.webp" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            // Keep a copy so the background survives the original file being moved.
            var dir = Path.Combine(ConfigService.DataDir, "backgrounds");
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, Path.GetFileName(dlg.FileName));
            if (!string.Equals(Path.GetFullPath(dlg.FileName), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
                File.Copy(dlg.FileName, dest, true);
            T.BackgroundImage = dest;
            ApplyTheme();
            LoadValues();
        }
        catch (Exception ex) { HubDialog.Alert(Window.GetWindow(this), "Couldn't use that image", ex.Message); }
    }

    void ClearBg_Click(object sender, RoutedEventArgs e)
    {
        T.BackgroundImage = null;
        ApplyTheme();
        LoadValues();
    }

    void SaveTheme_Click(object sender, RoutedEventArgs e)
    {
        var name = HubDialog.Prompt(Window.GetWindow(this), "Save theme", "Give this look a name.",
            T.Name is "Custom" ? "" : T.Name, "e.g. My dark blue");
        if (string.IsNullOrWhiteSpace(name)) return;
        name = name.Trim();
        if (ThemePresets.All.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            name += " (custom)";
        var list = ConfigService.Current.CustomThemes;
        list.RemoveAll(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
        T.Name = name;
        list.Add(T.Clone());
        ConfigService.Save();
        BuildPresets();
    }

    void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        ConfigService.Current.DisplayName = NameBox.Text.Trim();
        ConfigService.SaveSoon();
    }

    void MinimizeBox_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Current.MinimizeOnLaunch = MinimizeBox.IsChecked == true;
        ConfigService.Save();
    }

    void HotkeyBox_Click(object sender, RoutedEventArgs e)
    {
        ConfigService.Current.HotkeyEnabled = HotkeyBox.IsChecked == true;
        ConfigService.Save();
        (Application.Current.MainWindow as MainWindow)?.SetHotkey(ConfigService.Current.HotkeyEnabled);
        BuildAppStatus();
    }

    void StartupBox_Click(object sender, RoutedEventArgs e) =>
        ToggleShortcut(ShortcutService.StartupLink, StartupBox.IsChecked == true, "--minimized");

    void StartMenuButton_Click(object sender, RoutedEventArgs e) =>
        ToggleShortcut(ShortcutService.StartMenuLink, !ShortcutService.Exists(ShortcutService.StartMenuLink));

    void DesktopButton_Click(object sender, RoutedEventArgs e) =>
        ToggleShortcut(ShortcutService.DesktopLink, !ShortcutService.Exists(ShortcutService.DesktopLink));

    void ToggleShortcut(string link, bool create, string args = "")
    {
        try
        {
            if (create) ShortcutService.Create(link, args);
            else ShortcutService.Remove(link);
        }
        catch (Exception ex) { HubDialog.Alert(Window.GetWindow(this), "Couldn't update the shortcut", ex.Message); }
        RefreshShortcutStatus();
    }

    void OpenData_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ConfigService.DataDir);
        Process.Start("explorer.exe", $"\"{ConfigService.DataDir}\"");
    }

    void Export_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog
        {
            Title = "Back up Orpheus settings",
            FileName = $"Orpheus-backup-{DateTime.Now:yyyy-MM-dd}.json",
            Filter = "Orpheus backup|*.json",
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        ConfigService.Save();
        File.Copy(ConfigService.FilePath, dlg.FileName, true);
    }

    void Import_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Restore Orpheus settings", Filter = "Orpheus backup (*.json, *.zip)|*.json;*.zip|All files|*.*",
            InitialDirectory = Directory.Exists(BackupService.Folder) ? BackupService.Folder : null,
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            bool zip = dlg.FileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            if (!zip && new FileInfo(dlg.FileName).Length > ConfigService.MaxConfigBytes)
                throw new InvalidDataException("The file is too large to be an Orpheus backup.");
            var json = zip ? BackupService.ReadConfigFromZip(dlg.FileName) : File.ReadAllText(dlg.FileName);
            var cfg = ConfigService.Parse(json) ?? throw new InvalidDataException("The file is empty.");

            // A backup decides what every tile runs, so make the risky parts visible before trusting it.
            int admin = cfg.Apps.Count(a => a.RunAsAdmin);
            int network = cfg.Apps.Count(a => PathSafety.IsRemote(a.Path));
            var warning = "Only restore backups you made yourself: a backup can contain apps that run any program.";
            if (admin > 0) warning += $"\n• {admin} app{(admin == 1 ? "" : "s")} will run as administrator.";
            if (network > 0) warning += $"\n• {network} app{(network == 1 ? "" : "s")} open{(network == 1 ? "s" : "")} something on a network share.";
            if (cfg.Modules.Count > 0) warning += $"\n• {cfg.Modules.Count} hub module{(cfg.Modules.Count == 1 ? "" : "s")}: each will ask for your approval before it runs.";
            if (!HubDialog.Confirm(Window.GetWindow(this), "Restore backup?",
                    $"This replaces your current apps, dashboard and theme with the backup ({cfg.Apps.Count} apps, {cfg.Widgets.Count} widgets).\n\n{warning}", "Restore"))
                return;
            // A backup can't pre-approve modules: each one asks again before its program runs.
            foreach (var m in cfg.Modules) m.ApprovedHash = "";
            ConfigService.Replace(cfg);
            (Application.Current.MainWindow as MainWindow)?.ReloadAll();
        }
        catch (Exception ex) { HubDialog.Alert(Window.GetWindow(this), "That backup couldn't be read", ex.Message); }
    }

    void ResetDashboard_Click(object sender, RoutedEventArgs e)
    {
        if (!HubDialog.Confirm(Window.GetWindow(this), "Reset widgets?",
                "Your widgets (including notes and to-dos) will be replaced with the default set.", "Reset"))
            return;
        ConfigService.Current.Widgets = Defaults.DefaultWidgets();
        ConfigService.Save();
        (Application.Current.MainWindow as MainWindow)?.Dashboard.Build();
    }
}
