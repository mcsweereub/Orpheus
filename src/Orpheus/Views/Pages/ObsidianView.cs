using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Orpheus.Helpers;
using Orpheus.Interop;
using Orpheus.Services.Notes;

namespace Orpheus.Views.Pages;

/// <summary>
/// The real Obsidian, filling the Notes page. Orpheus starts it when the page is first opened, keeps its window lined up
/// with this one, and lets it go when Orpheus closes.
/// </summary>
public sealed class ObsidianView : UserControl
{
    readonly Border _area = new() { Focusable = false };
    readonly TextBlock _title, _text;
    readonly WrapPanel _buttons = new() { Margin = new Thickness(0, 16, 0, 0) };
    readonly DispatcherTimer _watch;
    DockedWindow? _dockedNow;
    DockedWindow? _docked { get => _dockedNow; set { if (_dockedNow == value) return; _dockedNow = value; DockedChanged?.Invoke(); } }
    /// <summary>Obsidian moved in or out.</summary>
    public event Action? DockedChanged;
    public bool IsDocked => _dockedNow != null;
    Window? _window;
    DateTime _started;
    string? _open;
    bool _starting, _popped, _startedByUs, _wasDocked;

    /// <summary>The docked window is in place over the page (tests).</summary>
    internal bool InPlace => _docked is { } d && d.Exists && Area() is { } at && d.IsAt(at);
    internal IntPtr Docked => _docked?.Handle ?? 0;

    public ObsidianView()
    {
        _title = Ui.Text("", 20, weight: FontWeights.SemiBold);
        _text = Ui.Text("", 14, "SubTextBrush");
        _text.TextWrapping = TextWrapping.Wrap;
        _text.TextTrimming = TextTrimming.None;
        _text.Margin = new Thickness(0, 8, 0, 0);
        var said = new StackPanel { MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        said.Children.Add(_title);
        said.Children.Add(_text);
        said.Children.Add(_buttons);
        _area.Child = said;
        Content = _area;

        _watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(300) };
        _watch.Tick += (_, _) => Watch();
        _area.SizeChanged += (_, _) => Follow();
        IsVisibleChanged += (_, _) => { if (IsVisible) Watch(); else _docked?.Hide(); };
        Loaded += (_, _) =>
        {
            if (_window != null || Window.GetWindow(this) is not { } w) return;
            _window = w;
            w.LocationChanged += (_, _) => Follow();
            w.StateChanged += (_, _) => Follow();
            w.Closed += (_, _) => _watch.Stop();
        };
    }

    /// <summary>The page is shown: bring Obsidian up if it isn't.</summary>
    public void Activate()
    {
        _watch.Start();
        if (_docked is { Exists: true }) { if (_open != null) Start(); Watch(); return; }
        _popped = false;
        Start();
    }

    /// <summary>Opens a note (its path in the notes folder).</summary>
    public void OpenNote(string path)
    {
        _open = path;
        if (IsVisible) Start();
    }

    /// <summary>Once, after whatever is happening now: opening a note shows the page first, and that mustn't open something else.</summary>
    async void Start()
    {
        if (_starting) return;
        _starting = true;
        await Dispatcher.Yield(DispatcherPriority.Background);
        _starting = false;
        Run();
    }

    void Run()
    {
        if (ObsidianApp.VaultId(NotesStore.Folder) is not { } id) { AskForVault(); return; }
        bool running = _docked is { Exists: true } || Find() != 0;
        // Nothing asked for: the vault, on whatever it was showing last.
        var link = "obsidian://open?vault=" + id;
        if (_open is { } note)
        {
            _open = null;
            try { if (NotesStore.Resolve(note) is var file && File.Exists(file)) link = NotesVault.OpenUri(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) { }
        }
        else if (running) { Watch(); return; }
        if (!running) { _startedByUs = true; _started = DateTime.UtcNow; Say("Opening Obsidian…", ""); }
        if (ObsidianApp.Run(link) is { } problem) Say("Obsidian didn't open", problem, ("Try again", Start));
    }

    void AskForVault() => Say("One step in Obsidian first",
        $"Obsidian needs to be told about your notes folder once. Press the button, then in Obsidian choose \"Open folder as vault\" and pick:\n\n{NotesStore.Folder}\n\nIt will move in here by itself.",
        ("Open Obsidian", () => { _startedByUs = true; if (ObsidianApp.Run(ObsidianApp.ChooseVault) is { } problem) Say("Obsidian didn't open", problem); }),
        ("Copy the folder's path", () => { try { Clipboard.SetText(NotesStore.Folder); } catch (System.Runtime.InteropServices.COMException) { } }));

    static IntPtr Find() => DockedWindow.Find("Obsidian", t => ObsidianApp.IsVaultWindow(t, NotesStore.Folder));

    /// <summary>Takes over Obsidian's window when it appears, and puts it back if it was moved, minimised or closed.</summary>
    void Watch()
    {
        if (_docked is { Exists: false })
        {
            _docked = null;
            _wasDocked = true;
            if (IsVisible) Say("Obsidian is closed", "Your notes are saved.", ("Open it again", () => { _wasDocked = false; Start(); }));
        }
        if (_docked is { ShownElsewhere: true } d && !IsVisible) { d.Release(); _docked = null; return; } // opened from outside Orpheus: let it be a window
        if (_docked == null && IsVisible && !_popped && _window != null && Find() is var found && found != 0)
        {
            _docked = DockedWindow.Take(found, new WindowInteropHelper(_window).Handle);
            _wasDocked = false;
            Say("", "");
        }
        if (_docked == null && _started != default && !_wasDocked && !_popped && IsVisible && DateTime.UtcNow - _started > TimeSpan.FromSeconds(30))
        {
            _started = default;
            Say("Obsidian is taking a while", "It may be updating, or asking something in its own window.", ("Try again", Start));
        }
        Place();
    }

    void Follow() => Place(following: true);

    void Place(bool following = false)
    {
        if (_docked is { Exists: true } d && IsVisible && Area() is { } at) d.Place(at, following);
    }

    /// <summary>The page's area in screen pixels, or null while the window is minimised.</summary>
    DockedWindow.RECT? Area()
    {
        if (_window == null || _window.WindowState == WindowState.Minimized || PresentationSource.FromVisual(_area) == null) return null;
        Point a = _area.PointToScreen(new(0, 0)), b = _area.PointToScreen(new(_area.ActualWidth, _area.ActualHeight));
        return new() { L = (int)Math.Round(a.X), T = (int)Math.Round(a.Y), R = (int)Math.Round(b.X), B = (int)Math.Round(b.Y) };
    }

    /// <summary>Lets Obsidian be its own window until Notes is opened again.</summary>
    public void PopOut()
    {
        if (_docked is not { } d) return;
        _popped = true;
        _docked = null;
        d.Release();
        Say("Obsidian is in its own window", "", ("Bring it back here", () => { _popped = false; Start(); }));
    }

    /// <summary>
    /// Orpheus is closing, or the page is going: Obsidian mustn't be left owned by a window that's about to vanish. One
    /// that Orpheus started is asked to close, as its own X would; one you had open stays open.
    /// </summary>
    public void Leave(bool closing)
    {
        _watch.Stop();
        _docked?.Release(close: closing && _startedByUs);
        _docked = null;
    }

    void Say(string title, string text, params (string Label, Action Do)[] buttons)
    {
        _title.Text = title;
        _text.Text = text;
        _buttons.Children.Clear();
        foreach (var (label, act) in buttons)
        {
            var b = new Button { Content = label, Margin = new Thickness(0, 0, 8, 8) };
            b.Click += (_, _) => act();
            _buttons.Children.Add(b);
        }
    }
}
