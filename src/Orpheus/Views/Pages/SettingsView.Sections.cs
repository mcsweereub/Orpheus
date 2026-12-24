using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Orpheus.Helpers;

namespace Orpheus.Views.Pages;

// Settings is a list of sections on the left with one of them on the right, or a drop-down above it when the window is narrow.
// Each section is a panel in SettingsView.xaml called "Sec" and its key.
public partial class SettingsView
{
    sealed record Section(string Key, string Group, string Glyph, string Title, string About);

    static readonly Section[] Sections =
    [
        new("General", "Orpheus", "\uE713", "General", "Your name, the page Orpheus opens on, and its shortcuts."),
        new("Appearance", "Orpheus", "\uE790", "Appearance", "Themes, colours, fonts and the background."),
        new("Dashboard", "Orpheus", "\uE80F", "Dashboard", "How the Swarm and its panels are arranged, and the layouts you've saved."),
        new("Voice", "Orpheus", "\uE720", "Voice", "Talking to Orpheus, and how it talks back."),
        new("Notifications", "Orpheus", "\uE7E7", "Notifications", "What Orpheus and its modules may tell you about."),
        new("Modules", "Apps and AI", "\uE71D", "Modules", "Your modules, how they start, and how they've been running."),
        new("Claude", "Apps and AI", "\uE8BD", "Claude", "The Claude page, which model does what, and what it has used."),
        new("LocalAi", "Apps and AI", "\uE99A", "Local AI", "Models that run on this PC through Ollama."),
        new("Notes", "Apps and AI", "\uE70B", "Notes", "Where your notes are kept, and Obsidian."),
        new("Keys", "You and this PC", "\uE8D7", "Keys and subscriptions", "The accounts you're signed in to, and the keys your modules use."),
        new("Devices", "You and this PC", "\uE975", "Devices", "Your other PCs and phones, and what they share with this one."),
        new("Setup", "You and this PC", "\uE895", "Setup and updates", "New versions, what's installed, and setting up another PC."),
        new("Data", "You and this PC", "\uE8B7", "Data and backups", "Where everything is kept, and copies of it."),
    ];

    const double NarrowBelow = 760;

    readonly Dictionary<string, RadioButton> _sectionButtons = new();
    Controls.ChoiceButton _sectionPick = null!;
    string _section = "";

    /// <summary>The section on screen.</summary>
    internal string SectionShown => _section;

    void BuildSections()
    {
        BuildKeys();
        BuildDevices();
        BuildSetup();

        string group = "";
        foreach (var s in Sections)
        {
            if (s.Group != group)
            {
                var head = Ui.Label(s.Group);
                head.Margin = new Thickness(12, group.Length == 0 ? 8 : 20, 0, 8);
                SectionList.Children.Add(head);
                group = s.Group;
            }
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var glyph = Ui.Glyph(s.Glyph, 14);
            glyph.ClearValue(TextBlock.ForegroundProperty); // the button's own colour, like the sidebar
            glyph.Margin = new Thickness(0, 0, 12, 0);
            glyph.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(glyph);
            row.Children.Add(new TextBlock { Text = s.Title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
            var b = new RadioButton { Content = row, GroupName = "SettingsSection" }.Styled("NavButton");
            System.Windows.Automation.AutomationProperties.SetName(b, s.Title);
            b.Checked += (_, _) => ShowSection(s.Key);
            _sectionButtons[s.Key] = b;
            SectionList.Children.Add(b);
        }

        _sectionPick = new Controls.ChoiceButton { MinWidth = 220 };
        _sectionPick.SetOptions(Sections.Select(s => (s.Title, s.Key)), "");
        _sectionPick.Picked += ShowSection;
        SectionPickHost.Content = _sectionPick;
        SizeChanged += (_, _) => FitSections();
        FitSections();
        ShowSection("General");
    }

    void FitSections()
    {
        bool narrow = ActualWidth > 0 && ActualWidth < NarrowBelow;
        SectionNav.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
        SectionPickHost.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Shows one section, by key (see <see cref="Sections"/>). "Link" is part of Devices.</summary>
    public void ShowSection(string key)
    {
        bool link = key == "Link";
        if (link) key = "Devices";
        if (Sections.FirstOrDefault(s => s.Key == key) is not { } section) return;
        if (_section != key)
        {
            _section = key; // first: ticking the button comes back here
            foreach (var s in Sections) ((UIElement)FindName("Sec" + s.Key)).Visibility = s.Key == key ? Visibility.Visible : Visibility.Collapsed;
            SectionTitle.Text = section.Title;
            SectionAbout.Text = section.About;
            _sectionButtons[key].IsChecked = true;
            _sectionPick.Select(key);
            SectionScroll.ScrollToVerticalOffset(0);
            RefreshSection();
        }
        // The device list above it fills in later, so its place is only known once it's laid out.
        if (link) Dispatcher.BeginInvoke(() => LinkPanel.BringIntoView(new Rect(0, -60, 10, Math.Max(200, SectionScroll.ViewportHeight - 80))), DispatcherPriority.Loaded);
    }

    /// <summary>Brings the section on screen up to date. Nothing is looked up for the others.</summary>
    void RefreshSection()
    {
        _healthTimer.IsEnabled = IsVisible && _section == "Modules";
        if (!IsVisible) return;
        switch (_section)
        {
            case "General": RefreshShortcutStatus(); break;
            case "Dashboard": ShowHeroes(); break; // it may have been dragged since
            case "Voice": ShowVoice(); break;
            case "Notifications": BuildNotifications(); break;
            case "Modules": BuildModulesList(); BuildHealth(); break;
            case "Claude": RefreshClaude(); RefreshUsage(); break;
            case "LocalAi": RefreshLocalAi(); break;
            case "Notes": RefreshNotes(); break;
            case "Keys": RefreshKeys(); break;
            case "Devices": RefreshDevices(); RefreshLink(); break;
            case "Setup": BuildAppStatus(); RefreshSetup(); break;
            case "Data": RefreshBackup(); break;
        }
    }

    // ---------------- pieces the Keys, Devices and Setup sections share ----------------

    /// <summary>A card added to a section, and the stack inside it.</summary>
    static StackPanel AddCard(Panel into, string? heading = null)
    {
        if (heading != null) into.Children.Add(new TextBlock { Text = heading }.Styled("SectionHeader"));
        var inside = new StackPanel();
        into.Children.Add(new Border { Child = inside }.Styled("Card"));
        return inside;
    }

    /// <summary>One thing with its state: a dot, its name and a line about it, then buttons on the right.</summary>
    static DockPanel ItemRow(string? dot, string title, string about, params UIElement[] right)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        foreach (var r in right) buttons.Children.Add(r);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        if (dot != null)
        {
            var d = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 12, 0) };
            d.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, dot);
            DockPanel.SetDock(d, Dock.Left);
            row.Children.Add(d);
        }
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = Ui.Text(title, 14);
        name.TextWrapping = TextWrapping.Wrap;
        words.Children.Add(name);
        if (about.Length > 0)
        {
            var line = Hint(about);
            line.Margin = new Thickness(0, 4, 0, 0);
            line.LineHeight = 18;
            words.Children.Add(line);
        }
        row.Children.Add(words);
        return row;
    }

    static Button SmallButton(string text, Action click, string? tip = null)
    {
        var b = new Button { Content = text, Margin = new Thickness(8, 0, 0, 0), ToolTip = tip };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>Says what stopped something that opens a window of its own, if anything did.</summary>
    void Tell(string title, string? problem)
    {
        if (problem != null) HubDialog.Alert(Window.GetWindow(this), title, problem);
    }

    /// <summary>"just now", "3 hours ago", "2 Dec".</summary>
    static string Ago(DateTime utc)
    {
        var t = DateTime.UtcNow - utc;
        return t.TotalMinutes < 2 ? "just now" : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} minutes ago"
            : t.TotalHours < 24 ? $"{(int)t.TotalHours} {((int)t.TotalHours == 1 ? "hour" : "hours")} ago"
            : t.TotalDays < 7 ? $"{(int)t.TotalDays} {((int)t.TotalDays == 1 ? "day" : "days")} ago" : utc.ToLocalTime().ToString("d MMM yyyy");
    }
}
