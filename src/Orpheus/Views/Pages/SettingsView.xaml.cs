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
        ("Background", "Background"),
        ("Surface", "Cards & sidebar"),
        ("SurfaceAlt", "Buttons & inputs"),
        ("Line", "Borders"),
        ("Text", "Text"),
        ("SubText", "Secondary text"),
    };

    static readonly string[] AccentColors =
    {
        "#7C8CFF", "#3D63F2", "#38BDF8", "#2DD4BF", "#4FD18B", "#A3E635",
        "#FACC15", "#FF8A5C", "#F43F5E", "#E0517A", "#B57CFF", "#E5E5E5",
    };

    /// <summary>Label shown, and the value saved. The first is the default (Windows 11's UI font).</summary>
    static readonly (string Label, string Value)[] FontChoices =
    {
        ("Segoe UI Variable", ThemePresets.DefaultFont), ("Segoe UI", "Segoe UI"), ("Bahnschrift", "Bahnschrift"),
        ("Calibri", "Calibri"), ("Cascadia Code", "Cascadia Code"), ("Consolas", "Consolas"), ("Georgia", "Georgia"),
        ("Trebuchet MS", "Trebuchet MS"), ("Verdana", "Verdana"),
    };

    readonly Dictionary<string, (TextBox Box, Border Swatch)> _colorRows = new();
    bool _loading = true; // sliders fire ValueChanged while XAML loads; ignore until LoadValues finishes

    static ThemeSettings T => ConfigService.Current.Theme;

    public SettingsView()
    {
        InitializeComponent();
        BuildColorRows();
        BuildAccentPalette();
        BuildFonts();
        BuildStartPage();
        BuildIdleAndBackupChoices();
        BuildLocalAi();
        BuildLink();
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
            box.TextChanged += (_, _) =>
            {
                if (_loading || !ThemeService.TryParseColor(box.Text, out var c)) return;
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
        foreach (var (label, value) in FontChoices)
        {
            var name = value;
            var rb = new RadioButton { Content = label, Tag = value, GroupName = "Font", FontFamily = new FontFamily(value) };
            rb.Styled("ChipButton");
            rb.Checked += (_, _) =>
            {
                if (_loading) return;
                T.FontFamily = name;
                ApplyTheme();
            };
            FontPanel.Children.Add(rb);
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

    void EffectSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || EffectValue == null) return;
        T.BackgroundEffectStrength = Math.Round(e.NewValue, 2);
        EffectValue.Text = $"{T.BackgroundEffectStrength:P0}";
        ApplyTheme();
    }

    void BuildStartPage()
    {
        foreach (var p in new[] { "Dashboard", "Apps" })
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
        bool selected = string.Equals(T.Name, p.Name, StringComparison.OrdinalIgnoreCase);

        var inner = new Grid();
        inner.Children.Add(new Border
        {
            Width = 54, Height = 34, CornerRadius = new CornerRadius(6), Background = Br(p.Surface),
            BorderBrush = Br(p.Line), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Child = new Border { Width = 20, Height = 6, CornerRadius = new CornerRadius(3), Background = Br(p.Accent), Margin = new Thickness(7, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top },
        });
        inner.Children.Add(new TextBlock
        {
            Text = p.Name, Foreground = Br(p.Text), FontWeight = FontWeights.SemiBold, FontSize = 13.5,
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
                // An Instrument scheme is a whole look: its font and corner radius come with it (both can be changed after).
                if (p.LineStrong != null)
                {
                    T.FontFamily = ThemePresets.DefaultFont;
                    T.CornerRadius = p.CornerRadius;
                }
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
            foreach (var (key, (box, swatch)) in _colorRows)
            {
                var hex = GetColor(key);
                box.Text = hex;
                swatch.Background = new SolidColorBrush(ThemeService.ParseColor(hex, Colors.Gray));
            }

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

            foreach (RadioButton rb in FontPanel.Children)
                rb.IsChecked = string.Equals(rb.Tag as string, T.FontFamily, StringComparison.OrdinalIgnoreCase);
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
            AboutText.Text = $"Orpheus {v?.ToString(3)} · Ctrl+F search apps · Ctrl+N add app · Ctrl+1/2/3 switch pages";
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

    static string GetColor(string key) =>
        typeof(ThemeSettings).GetProperty(key)?.GetValue(T) as string ?? "#808080";

    void SetColor(string key, string hex)
    {
        if (string.Equals(GetColor(key), hex, StringComparison.OrdinalIgnoreCase)) return;
        typeof(ThemeSettings).GetProperty(key)?.SetValue(T, hex);
        // The finer roles of a scheme were tuned to its base colours; once those change, let Orpheus work them out again.
        if (key is "Background" or "Surface" or "SurfaceAlt" or "Line") { T.Hover = T.Track = T.LineStrong = null; }
        if (key is "Text" or "SubText") { T.Text2 = T.Faint = null; }
        if (key is "Background") { T.Warning = T.Success = T.Danger = null; }
        if (key is "Accent") T.OnAccent = null;
        if (!T.Name.EndsWith("(custom)")) T.Name = "Custom";
        ApplyTheme();
        BuildPresets();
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
        if (!HubDialog.Confirm(Window.GetWindow(this), "Reset dashboard?",
                "Your widgets (including notes and to-dos) will be replaced with the default set.", "Reset"))
            return;
        ConfigService.Current.Widgets = Defaults.DefaultWidgets();
        ConfigService.Save();
        (Application.Current.MainWindow as MainWindow)?.Dashboard.Build();
    }
}
