using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Orpheus.Controls;
using Orpheus.Helpers;
using Xunit;

// Motion.Override is one switch for the whole program, so tests that set it can't run side by side.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace Orpheus.Tests;

/// <summary>What the shared cover shows, and when it gives way to the page. Opening web pages needs a browser: --capture --part loading.</summary>
public class LoadingCoverTests
{
    [Fact]
    public void Busy_over_a_page_that_is_showing_waits_a_moment() => Sta((cover, page) =>
    {
        cover.Busy("Working…");
        Assert.Equal(Visibility.Visible, page.Visibility);
        Wait(600);
        Assert.Equal(Visibility.Hidden, page.Visibility);
        Assert.Equal(Visibility.Visible, cover.Visibility);
        cover.Lift();
        Assert.Equal(Visibility.Visible, page.Visibility);
        Assert.Equal(Visibility.Collapsed, cover.Visibility);
    });

    [Fact]
    public void Quick_work_never_hides_the_page() => Sta((cover, page) =>
    {
        cover.Busy("Working…");
        cover.Lift();
        Wait(600);
        Assert.Equal(Visibility.Visible, page.Visibility);
        Assert.False(cover.IsUp);
    });

    [Fact]
    public void Say_shows_at_once_with_its_buttons_and_Busy_takes_them_away() => Sta((cover, page) =>
    {
        int pressed = 0;
        cover.Say("It stopped", "Why.", ("Try again", () => pressed++), ("Open log", () => { }));
        Assert.Equal(Visibility.Hidden, page.Visibility);
        Assert.Equal(["Try again", "Open log"], cover.Buttons.Select(b => (string)b.Content));
        cover.Buttons.First().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Assert.Equal(1, pressed);

        cover.Busy("Starting…");
        Assert.Empty(cover.Buttons);
        Assert.Equal(Visibility.Visible, cover.Visibility);
        Assert.Equal("Starting…", AutomationProperties.GetName(cover.Children.OfType<BusyRing>().Single()));
    });

    [Fact]
    public void A_long_wait_counts_its_seconds_unless_the_text_does() => Sta((cover, _) =>
    {
        cover.CountAfter = TimeSpan.Zero;
        cover.Busy("Starting…", "Step one");
        Assert.EndsWith("seconds so far", cover.Waited);
        cover.Busy("Starting…", "Waiting (12 of 60 s)", counted: true);
        Assert.Equal("", cover.Waited);
        cover.CountAfter = TimeSpan.FromSeconds(10);
        cover.Busy("Starting…", "Step two");
        Assert.Equal("", cover.Waited);
    });

    [Fact]
    public void It_fades_before_the_page_shows_when_animations_are_on() => Sta((cover, page) =>
    {
        Motion.Override = true;
        cover.Say("Stopped", "");
        Wait(50);
        cover.Lift();
        Assert.Equal(Visibility.Hidden, page.Visibility);
        Wait(700);
        Assert.Equal(Visibility.Visible, page.Visibility);
        Assert.Equal(Visibility.Collapsed, cover.Visibility);
        Assert.Equal(1, cover.Opacity);
    });

    static void Wait(int ms)
    {
        var frame = new DispatcherFrame();
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); frame.Continue = false; };
        t.Start();
        Dispatcher.PushFrame(frame);
    }

    /// <summary>On a thread WPF can use, in a real window far off the screen, with animations off unless the test turns them on.</summary>
    static void Sta(Action<LoadingCover, FrameworkElement> test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Motion.Override = false;
                var page = new Border();
                var cover = new LoadingCover { Page = page };
                var window = new Window
                {
                    Resources = (ResourceDictionary)Application.LoadComponent(new Uri("/Orpheus;component/Themes/Styles.xaml", UriKind.Relative)),
                    Content = new Grid { Children = { page, cover } }, Width = 300, Height = 200, Left = -20000, Top = -20000,
                    ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None,
                };
                window.Show();
                Wait(20);
                test(cover, page);
                window.Close();
            }
            catch (Exception ex) { error = ex; }
            finally { Motion.Override = null; Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
