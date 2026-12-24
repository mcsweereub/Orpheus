using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Orpheus.Helpers;
using Orpheus.Services;

namespace Orpheus;

/// <summary>
/// The bar across the top of every page and module: the date, the time and the profile button. Its menu holds
/// what isn't a place to work in: settings, keys, devices and updates, and what you can do to the dashboard.
/// </summary>
public partial class MainWindow
{
    readonly DispatcherTimer _clock = new();
    int _updates;

    void StartTopBar()
    {
        _clock.Tick += (_, _) => ShowClock();
        // Nothing to keep up to date while nobody can see it.
        StateChanged += (_, _) => ShowClock();
        TopBar.SizeChanged += (_, _) => ShowClock();
        NavSettings.Checked += (_, _) => ProfileButton.Tag = "on";
        NavSettings.Unchecked += (_, _) => ProfileButton.Tag = null;
        foreach (var nav in new[] { NavDashboard, NavToday }) { nav.Checked += (_, _) => ShowGreeting(); nav.Unchecked += (_, _) => ShowGreeting(); }
        ShowClock();

        Updates.Changed += () => Dispatcher.BeginInvoke(ShowUpdates);
        ShowUpdates();
        // Not while Orpheus is still opening. After that it's asked every hour, and looks once a day.
        _dailyCheck.Tick += async (_, _) => { _dailyCheck.Interval = TimeSpan.FromHours(1); await Updates.DailyCheck(); };
        Loaded += (_, _) => _dailyCheck.Start();
    }

    readonly DispatcherTimer _dailyCheck = new() { Interval = TimeSpan.FromSeconds(45) };

    void ShowUpdates() => ShowUpdates(ConfigService.Current.CheckForUpdates ? Updates.Count : 0);

    void ShowClock()
    {
        _clock.Stop();
        if (WindowState == WindowState.Minimized) return;
        var now = DateTime.Now;
        var gb = CultureInfo.GetCultureInfo("en-GB");
        DateText.Text = now.ToString(TopBar.ActualWidth is > 0 and < 820 ? "ddd d MMM" : "dddd d MMMM", gb);
        DateText.Visibility = TopBar.ActualWidth is > 0 and < 620 ? Visibility.Collapsed : Visibility.Visible; // the greeting needs the room
        TimeText.Text = now.ToString("HH:mm", gb);
        _clock.Interval = TimeSpan.FromMilliseconds(Math.Max(200, 60_050 - now.Second * 1000 - now.Millisecond)); // just after the minute turns
        _clock.Start();
    }

    /// <summary>A dot on the profile button, and a count in its menu, while updates are waiting.</summary>
    public void ShowUpdates(int waiting)
    {
        _updates = waiting;
        ProfileDot.Visibility = waiting > 0 ? Visibility.Visible : Visibility.Collapsed;
        ProfileButton.ToolTip = waiting > 0 ? $"Settings, keys, devices · {UpdateWords(waiting)}" : "Settings, keys, devices and updates";
    }

    /// <summary>The dashboard and Today greet you from the bar; other pages have titles of their own.</summary>
    void ShowGreeting() => Greeting.Visibility = Greeting.Text.Length > 0 && (NavDashboard.IsChecked == true || NavToday.IsChecked == true) ? Visibility.Visible : Visibility.Collapsed;

    static string UpdateWords(int n) => $"{n} {(n == 1 ? "update" : "updates")}";

    void ProfileButton_Click(object sender, RoutedEventArgs e) => OpenProfile();

    ContextMenu? _profile;

    long _profileClosed;

    void OpenProfile()
    {
        // Pressing the button while the menu is open closes it; the click that follows shouldn't open it again.
        if (Environment.TickCount64 - _profileClosed < 250) return;
        var menu = ProfileMenu();
        menu.PlacementTarget = ProfileButton;
        menu.Placement = PlacementMode.Custom;
        // Its right edge lines up with the button's, so it opens inwards. Both sizes are in screen pixels.
        menu.CustomPopupPlacementCallback = (popup, target, _) =>
            [new CustomPopupPlacement(new Point(target.Width - popup.Width, target.Height + 6), PopupPrimaryAxis.Horizontal)];
        // A click inside an embedded browser doesn't reach WPF, but the focus it takes does.
        KeyboardFocusChangedEventHandler away = (_, _) => menu.IsOpen = false;
        ModuleLayer.AddHandler(Keyboard.GotKeyboardFocusEvent, away, true);
        menu.Closed += (_, _) =>
        {
            ModuleLayer.RemoveHandler(Keyboard.GotKeyboardFocusEvent, away);
            _profile = null;
            _profileClosed = Environment.TickCount64;
        };
        _profile = menu;
        menu.IsOpen = true;
    }

    internal ContextMenu ProfileMenu()
    {
        var menu = new ContextMenu { MinWidth = 264 };
        var c = ConfigService.Current;

        var who = new StackPanel { Margin = new Thickness(0, 4, 0, 6) };
        who.Children.Add(Ui.Text(c.DisplayName.Length > 0 ? c.DisplayName : Environment.MachineName, 14, weight: FontWeights.SemiBold));
        who.Children.Add(Ui.Text($"{Environment.MachineName} · Orpheus {Version}", 12, "SubTextBrush"));
        // Words, not a choice: the mouse and the arrow keys pass over it.
        menu.Items.Add(new MenuItem { Header = who, IsHitTestVisible = false, Focusable = false });
        menu.Items.Add(new Separator());

        void Add(string glyph, string words, Action go, string keys = "", bool strong = false)
        {
            var item = new MenuItem { Header = new TextBlock { Text = words }, Icon = Ui.Glyph(glyph, 14, strong ? "AccentBrush" : "SubTextBrush"), InputGestureText = keys };
            item.Click += (_, _) => go();
            menu.Items.Add(item);
        }

        bool dash = NavDashboard.IsChecked == true, today = NavToday.IsChecked == true;
        if (dash)
        {
            Add("\uE710", "Add a widget…", () => _dash?.Do("add"));
            Add("\uE7C2", "Arrange panels", () => _dash?.Do("arrange"));
            Add("\uF0E2", "Layouts…", () => _dash?.Do("layouts"));
        }
        if (dash || today)
        {
            Add("\uE72C", "Refresh", () => _dash?.Do("refresh"));
            menu.Items.Add(new Separator());
        }
        Add("\uE713", "Settings", () => Navigate("Settings"), "Ctrl+3");
        Add("\uE8D7", "Keys and subscriptions", () => Navigate("Settings:Keys"));
        Add("\uE975", "Devices", () => Navigate("Settings:Devices"));
        Add("\uE895", "Setup and updates", () => Navigate("Settings:Setup"), _updates > 0 ? UpdateWords(_updates) : "", _updates > 0);
        Add("\uE8B7", "Data and backups", () => Navigate("Settings:Data"));
        return menu;
    }

#if DEBUG
    internal ContextMenu? ProfileMenuForTest => _profile;
#endif

    /// <summary>This build's version, as shown to people.</summary>
    public static string Version { get; } = typeof(MainWindow).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";
}
