using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Orpheus.Helpers;
using Orpheus.Services;
using Orpheus.Services.Notes;

namespace Orpheus.Views.Pages;

/// <summary>
/// Orpheus's Notes: a home for what you and your modules write down. The page (a Milkdown editor bundled into the exe)
/// runs in an embedded browser with no network access; it asks Orpheus for every read and write over web messages,
/// and Orpheus keeps the notes as Markdown files in the notes folder.
/// </summary>
public sealed class NotesView : UserControl
{
    const string Origin = "https://orpheus-notes.local/";
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    readonly Grid _body = new();
    readonly TextBlock _message;
    WebView2? _web;
    bool _initialising, _pageReady;
    string? _openWhenReady;
    string? _themeScriptId;

    public NotesView()
    {
        _message = Ui.Text("Loading notes…", 14, "SubTextBrush");
        _message.HorizontalAlignment = HorizontalAlignment.Center;
        _message.VerticalAlignment = VerticalAlignment.Center;
        _message.TextWrapping = TextWrapping.Wrap;
        _message.MaxWidth = 520;
        _body.Children.Add(_message);
        Content = _body;

        NotesStore.Changed += OnStoreChanged;
        ThemeService.ThemeChanged += OnThemeChanged;
        Unloaded += (_, _) => { NotesStore.Changed -= OnStoreChanged; ThemeService.ThemeChanged -= OnThemeChanged; };
        Loaded += (_, _) =>
        {
            NotesStore.Changed -= OnStoreChanged; NotesStore.Changed += OnStoreChanged;
            ThemeService.ThemeChanged -= OnThemeChanged; ThemeService.ThemeChanged += OnThemeChanged;
        };
    }

    /// <summary>Shown: load the page the first time.</summary>
    public async void Activate()
    {
        try
        {
            NotesStore.Start();
            await EnsureWebView();
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or COMException or InvalidOperationException)
        {
            _message.Text = "Notes need the Microsoft Edge WebView2 Runtime. " + ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _message.Text = $"Couldn't open the notes folder ({NotesStore.Folder}): {ex.Message}\nChoose another folder in Settings → Notes.";
        }
    }

    /// <summary>Opens a note (by path) as soon as the page is ready.</summary>
    public void OpenNote(string path)
    {
        if (_pageReady) Post(new { t = "open", path });
        else _openWhenReady = path;
    }

#if DEBUG
    /// <summary>Capture test: types text at the end of the open note, as a person would.</summary>
    internal async Task TestTypeAsync(string text)
    {
        if (_web?.CoreWebView2 is not { } core) return;
        await core.ExecuteScriptAsync("(() => { const pm = document.querySelector('.ProseMirror'); pm.focus(); const s = getSelection(); s.selectAllChildren(pm); s.collapseToEnd(); })()");
        await core.CallDevToolsProtocolMethodAsync("Input.insertText", System.Text.Json.JsonSerializer.Serialize(new { text }));
    }
#endif

    void OnStoreChanged() => Dispatcher.BeginInvoke(() => Post(new { t = "changed" }));

    void OnThemeChanged() => Dispatcher.BeginInvoke(async () =>
    {
        if (_web?.CoreWebView2 is not { } core) return;
        _themeScriptId = await EmbeddedWeb.ApplyTheme(core, _themeScriptId, runNow: true);
        EmbeddedWeb.SetBackground(_web, "BgColor");
    });

    async Task EnsureWebView()
    {
        if (_web != null || _initialising) return;
        _initialising = true;
        try
        {
            var web = new WebView2 { Visibility = Visibility.Hidden };
            EmbeddedWeb.SetBackground(web, "BgColor");
            _body.Children.Add(web);
            await web.EnsureCoreWebView2Async(await EmbeddedWeb.Environment());
            var core = web.CoreWebView2;
            Lockdown(core);
            _themeScriptId = await EmbeddedWeb.ApplyTheme(core, null, runNow: false);
            // Every request is answered from inside the exe, so the page can't reach the network.
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = EmbeddedWeb.Serve(core.Environment, e.Request.Uri, Origin, "notes");
            core.WebMessageReceived += OnMessage;
            core.NavigationCompleted += (_, _) => { web.Visibility = Visibility.Visible; _message.Visibility = Visibility.Collapsed; };
            _web = web;
            core.Navigate(Origin + "notes.html");
        }
        finally { _initialising = false; }
    }

    void Lockdown(CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreHostObjectsAllowed = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsZoomControlEnabled = false;
#if !DEBUG
        s.AreDevToolsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
#endif
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith(Origin, StringComparison.Ordinal)) return;
            e.Cancel = true;
            OpenLink(e.Uri);
        };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenLink(e.Uri); };
        core.PermissionRequested += (_, e) =>
            e.State = e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead && e.Uri.StartsWith(Origin)
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _pageReady = false;
            core.Reload();
        });
    }

    static void OpenLink(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") Launcher.OpenWebPage(u.AbsoluteUri);
    }

    void Post(object message)
    {
        if (_web?.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json)); } catch (InvalidOperationException) { }
    }

    // ------------------------------------------------------------ requests from the page

    async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin, StringComparison.Ordinal)) return;
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement.Clone(); } catch (JsonException) { return; }
        string t = m.TryGetProperty("t", out var tv) ? tv.GetString() ?? "" : "";
        if (t == "ready")
        {
            _pageReady = true;
            if (_openWhenReady is { } p) { _openWhenReady = null; Post(new { t = "open", path = p }); }
            return;
        }
        if (!m.TryGetProperty("id", out var idv) || idv.ValueKind != JsonValueKind.Number) return;
        int id = idv.GetInt32();
        try
        {
            // File work happens off the UI thread; replies go back on it.
            var data = await Task.Run(() => Handle(t, m));
            Post(new { t = "reply", id, ok = true, data });
        }
        catch (NoteConflictException ex) { Post(new { t = "reply", id, ok = false, code = "conflict", error = ex.Message }); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            Post(new { t = "reply", id, ok = false, error = ex.Message });
        }
    }

    static string S(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static List<string> L(JsonElement m, string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToList() : new();

    static object? Handle(string t, JsonElement m)
    {
        switch (t)
        {
            case "list":
                return new
                {
                    notes = NotesStore.List().Select(Info).ToList(),
                    folders = NotesStore.Folders(),
                    root = NotesStore.Folder,
                    obsidian = ConfigService.Current.Notes.Obsidian,
                    inbox = NotesStore.InboxPath,
                };
            case "read":
                return Full(S(m, "path"));
            case "search":
                return NotesStore.Search(S(m, "q")).Select(h => new { h.Path, h.Title, h.Snippet }).ToList();
            case "save":
            {
                bool force = m.TryGetProperty("force", out var f) && f.ValueKind == JsonValueKind.True;
                string? Optional(string name) => m.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                // No body: the text wasn't touched, so the file's own is kept.
                var (path, version, updated) = NotesStore.Save(S(m, "path"), S(m, "version"), S(m, "title"), Optional("folder"),
                    L(m, "tags"), Optional("body"), force, loadedBody: Optional("loaded"));
                return new { path, version, updated = updated.ToString("o") };
            }
            case "create":
            {
                var rel = NotesStore.Create(S(m, "title"), S(m, "folder"), "", L(m, "tags"), "you");
                return Full(rel);
            }
            case "delete":
                NotesStore.Delete(S(m, "path"));
                return null;
            case "newFolder":
                NotesStore.CreateFolder(S(m, "name"));
                return null;
            case "reveal":
            {
                var full = NotesStore.Resolve(S(m, "path"));
                if (File.Exists(full)) Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { "/select," + full } });
                return null;
            }
            case "obsidian":
                if (NotesVault.Open(NotesStore.Resolve(S(m, "path"))) is { } problem) throw new InvalidOperationException(problem);
                return null;
            case "link":
                OpenLink(S(m, "url"));
                return null;
            default:
                throw new InvalidOperationException("Unknown request: " + t);
        }
    }

    static object Info(NoteInfo n) => new
    {
        n.Path, n.Title, n.Folder, n.Tags, n.Sources,
        SourceLabels = n.Sources.Select(NotesStore.SourceLabel).ToList(),
        Created = n.Created.ToString("o"), Updated = n.Updated.ToString("o"), n.Version,
    };

    static object Full(string rel)
    {
        var (note, version) = NotesStore.Read(rel);
        var clean = rel.Replace('\\', '/');
        return new
        {
            Path = clean, note.Title, Folder = clean.Contains('/') ? clean[..clean.LastIndexOf('/')] : "",
            note.Tags, note.Sources, SourceLabels = note.Sources.Select(NotesStore.SourceLabel).ToList(),
            Created = note.Created.ToString("o"), Updated = note.Updated.ToString("o"), Version = version, note.Body,
            ReadOnly = NoteFile.HasObsidianSyntax(note.Body),
        };
    }
}
