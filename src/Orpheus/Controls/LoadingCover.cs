using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Orpheus.Helpers;

namespace Orpheus.Controls;

/// <summary>
/// What a page shows until it's ready: a busy ring and what's happening, or what went wrong and a button. It takes turns
/// with the page (<see cref="Page"/>) rather than lying over it, because nothing in WPF can be drawn over an embedded browser.
/// <para>
/// <see cref="Busy"/> and <see cref="Say"/> put it up, <see cref="Lift"/> fades it out, and <see cref="Load"/> does the whole of
/// opening a web page: busy until the page has drawn, then lifted, or an error with "Try again".
/// </para>
/// </summary>
public sealed class LoadingCover : StackPanel
{
    /// <summary>A page that hasn't loaded by now is reported as not loading.</summary>
    internal TimeSpan Patience = TimeSpan.FromSeconds(30);
    /// <summary>Waiting longer than this shows how long it has been.</summary>
    internal TimeSpan CountAfter = TimeSpan.FromSeconds(10);
    /// <summary>Once a page's content is there, how long its slower pictures and scripts may hold it back.</summary>
    static readonly TimeSpan Stragglers = TimeSpan.FromSeconds(1);

    enum PageState { None, Loading, Failed, Loaded }

    readonly BusyRing _ring = new() { Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 16), Visibility = Visibility.Collapsed };
    readonly TextBlock _title, _text, _count;
    readonly WrapPanel _buttons = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
    readonly DispatcherTimer _hold = new(), _second = new() { Interval = TimeSpan.FromSeconds(1) }, _patience = new(), _drawn = new() { Interval = Stragglers };
    FrameworkElement? _page;
    CoreWebView2? _core;
    PageState _state;
    DateTime _since;
    /// <summary>The navigation that counts: the page before it reports its own end too, often as a failure.</summary>
    ulong _navigation;
    bool _up, _busy, _spoken, _errorPage;
    string _name = "";
    Func<string?>? _address;
    /// <summary>Where to go once a blank page has cleared the old one away (see <see cref="Go"/>).</summary>
    string? _next;

    /// <summary>The page this takes turns with. It's hidden while the cover is up.</summary>
    public FrameworkElement? Page
    {
        get => _page;
        set { _page = value; if (value != null && _up && !_hold.IsEnabled) value.Visibility = Visibility.Hidden; }
    }

    /// <summary>The web page didn't load: it needs loading again before there's anything to show.</summary>
    public bool PageFailed => _state == PageState.Failed;

    internal bool IsUp => _up;
    internal bool IsBusy => _up && _busy;
    internal string Title => _title.Text;
    internal string Detail => _text.Text;
    internal string Waited => _count.Text;
    internal IEnumerable<Button> Buttons => _buttons.Children.OfType<Button>();

    public LoadingCover()
    {
        MaxWidth = 560;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        _title = Line(Ui.Text("", 20, weight: FontWeights.SemiBold));
        _text = Line(Ui.Text("", 14, "SubTextBrush"));
        _text.Margin = new Thickness(0, 8, 0, 0);
        _count = Line(Ui.Text("", 12, "FaintBrush"));
        _count.Margin = new Thickness(0, 8, 0, 0);
        AutomationProperties.SetLiveSetting(_title, AutomationLiveSetting.Polite);
        foreach (var e in new UIElement[] { _ring, _title, _text, _count, _buttons }) Children.Add(e);
        Visibility = Visibility.Collapsed;

        _hold.Tick += (_, _) => { _hold.Stop(); Appear(); };
        _second.Tick += (_, _) => Count();
        _patience.Tick += (_, _) => Failed("It didn't answer in time.");
        _drawn.Tick += (_, _) => Opened();
        IsVisibleChanged += (_, _) => { if (IsVisible) Count(); };
    }

    static TextBlock Line(TextBlock t)
    {
        t.TextWrapping = TextWrapping.Wrap;
        t.TextTrimming = TextTrimming.None;
        t.TextAlignment = TextAlignment.Center;
        t.HorizontalAlignment = HorizontalAlignment.Center;
        return t;
    }

    // ------------------------------------------------------------ what it says

    /// <summary>
    /// Working: a ring, what's happening and, after ten seconds, for how long. Call it again to change the step. From a page
    /// that's showing, it waits a moment first so quick work doesn't flash.
    /// </summary>
    /// <param name="counted">The text already says how long it has been.</param>
    public void Busy(string title, string text = "", bool counted = false)
    {
        if (!_busy || title != _title.Text) _since = DateTime.UtcNow;
        _busy = true;
        Write(title, text);
        AutomationProperties.SetName(_ring, title);
        _ring.Visibility = Visibility.Visible;
        _count.Tag = counted;
        _second.Start();
        Count();
        if (_up) return;
        _up = true;
        if (TryFindResource("DurationSlow") is Duration { HasTimeSpan: true } wait) { _hold.Interval = wait.TimeSpan; _hold.Start(); }
        else Appear();
    }

    /// <summary>Not working, or not started: what and why, and what can be done. The first button is the main one.</summary>
    public void Say(string title, string text, params (string Label, Action Do)[] buttons)
    {
        _busy = false;
        _spoken = true;
        _second.Stop();
        _hold.Stop();
        _ring.Visibility = _count.Visibility = Visibility.Collapsed;
        Write(title, text);
        foreach (var (label, act) in buttons)
        {
            var b = new Button { Content = label, MinWidth = 104, Margin = new Thickness(4, 0, 4, 8) };
            if (_buttons.Children.Count == 0) b.Styled("AccentButton");
            b.Click += (_, _) => act();
            _buttons.Children.Add(b);
        }
        _up = true;
        Appear();
    }

    void Write(string title, string text)
    {
        bool news = _title.Text != title;
        _title.Text = title;
        _text.Text = text;
        _text.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _buttons.Children.Clear();
        if (news) UIElementAutomationPeer.FromElement(_title)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    void Count()
    {
        var waited = DateTime.UtcNow - _since;
        bool show = _busy && _count.Tag is false && waited >= CountAfter;
        _count.Text = show ? $"{waited.TotalSeconds:0} seconds so far" : "";
        _count.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    void Appear()
    {
        if (_page != null) _page.Visibility = Visibility.Hidden; // not Collapsed: it keeps its size, so it's laid out before it's seen
        BeginAnimation(OpacityProperty, null);
        Visibility = Visibility.Visible;
    }

    /// <summary>Fades out and shows the page. While the web page is still loading, it goes back to saying so instead.</summary>
    public void Lift()
    {
        if (_state == PageState.Failed) return;
        _spoken = false;
        if (_state == PageState.Loading) { Busy($"Opening {_name}…"); return; }
        if (!_up) return;
        _up = _busy = false;
        _hold.Stop();
        _second.Stop();
        if (Visibility != Visibility.Visible || !IsVisible || !Motion.Enabled || TryFindResource("DurationFast") is not Duration time) { Gone(); return; }
        var fade = new DoubleAnimationUsingKeyFrames { Duration = time, FillBehavior = FillBehavior.HoldEnd };
        fade.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromPercent(1), TryFindResource("EaseIn") as KeySpline ?? new KeySpline()));
        fade.Completed += (_, _) => { if (!_up) Gone(); };
        BeginAnimation(OpacityProperty, fade);
    }

    void Gone()
    {
        Visibility = Visibility.Collapsed;
        BeginAnimation(OpacityProperty, null);
        _ring.Visibility = Visibility.Collapsed;
        if (_page != null) _page.Visibility = Visibility.Visible;
    }

    // ------------------------------------------------------------ opening a web page

    /// <summary>
    /// Opens <paramref name="address"/> in <paramref name="web"/>, afresh if it's already there, and shows it once it has loaded. If it fails or
    /// takes too long, says so with "Try again". Anything said meanwhile (<see cref="Say"/>) stays up when it finishes.
    /// </summary>
    /// <param name="name">What's opening, as in "Opening Finigan…".</param>
    /// <param name="address">Asked again for each try, since a module's changes when it restarts. Null if there's nothing to open.</param>
    public void Load(WebView2 web, string name, Func<string?> address)
    {
        Page = web;
        Watch(web.CoreWebView2);
        (_name, _address, _next) = (name, address, null);
        _state = PageState.Loading;
        _spoken = _errorPage = false;
        _navigation = 0;
        _drawn.Stop();
        _patience.Stop();
        _patience.Interval = Patience;
        _patience.Start();
        Busy($"Opening {name}…");
        try { Go(web.CoreWebView2, address()); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { Failed(ex.Message); }
    }

    void Go(CoreWebView2 core, string? to)
    {
        if (to == null) { Failed("It isn't running."); return; }
        // To an address that differs only after the # (a module's new token) the browser stays on the page it has, even if
        // that belongs to a backend that's gone. So a blank page goes first.
        int hash = to.IndexOf('#');
        if (hash >= 0 && core.Source.Split('#')[0] == to[..hash]) (_next, to) = (to, Blank);
        core.Navigate(to);
    }

    const string Blank = "about:blank";

    void Watch(CoreWebView2 core)
    {
        if (_core == core) return;
        _core = core;
        core.NavigationStarting += (_, e) => { if (_state == PageState.Loading && !e.Cancel) _navigation = e.NavigationId; };
        core.ContentLoading += (_, e) => _errorPage = e.IsErrorPage;
        // Normally "completed" comes right after this. One slow picture mustn't keep a finished page hidden.
        core.DOMContentLoaded += (_, e) => { if (_state == PageState.Loading && e.NavigationId == _navigation && !_errorPage && core.Source != Blank) _drawn.Start(); };
        core.NavigationCompleted += (_, e) =>
        {
            if (_state != PageState.Loading || e.NavigationId != _navigation) return; // you're finding your way round the page, or it's the one before
            if (core.Source == Blank && e.IsSuccess)
            {
                // "replace", so going back never lands on the blank page.
                if (_next is { } next) { _next = null; _ = core.ExecuteScriptAsync($"location.replace({JsonSerializer.Serialize(next)})"); }
                return;
            }
            if (e.HttpStatusCode >= 400) Failed($"It answered with an error ({e.HttpStatusCode}).");
            else if (e.IsSuccess) Opened();
            // Cancelled: a newer navigation has taken over, and if none has, patience runs out.
            else if (e.WebErrorStatus != CoreWebView2WebErrorStatus.OperationCanceled) Failed(Why(e.WebErrorStatus));
        };
    }

    static string Why(CoreWebView2WebErrorStatus s) => s switch
    {
        CoreWebView2WebErrorStatus.Timeout => "It didn't answer in time.",
        CoreWebView2WebErrorStatus.ConnectionAborted or CoreWebView2WebErrorStatus.ConnectionReset or CoreWebView2WebErrorStatus.Disconnected => "The connection was cut off.",
        CoreWebView2WebErrorStatus.CannotConnect or CoreWebView2WebErrorStatus.Unknown => "It couldn't be reached.", // nobody listening is "unknown"
        _ => $"The browser reported: {s}.",
    };

    void Opened()
    {
        Settle(PageState.Loaded);
        if (!_spoken) Lift();
    }

    void Failed(string why)
    {
        Settle(PageState.Failed);
        if (!_spoken) Say($"{char.ToUpperInvariant(_name[0])}{_name[1..]} didn't open", why, ("Try again", TryAgain));
    }

    void TryAgain() { if (_page is WebView2 web && _address is { } a) Load(web, _name, a); }

    void Settle(PageState s)
    {
        _state = s;
        _patience.Stop();
        _drawn.Stop();
    }
}
