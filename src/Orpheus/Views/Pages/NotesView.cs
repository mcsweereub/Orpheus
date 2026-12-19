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
    const string Origin = "https://myhub-notes.local/";
    static Task<CoreWebView2Environment>? _environment;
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
        try
        {
            var script = ModuleView.ThemeScript();
            if (_themeScriptId != null) core.RemoveScriptToExecuteOnDocumentCreated(_themeScriptId);
            _themeScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            await core.ExecuteScriptAsync(script);
            if (Application.Current.Resources["BgColor"] is Color bg) _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, bg.R, bg.G, bg.B);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
    });

    async Task EnsureWebView()
    {
        if (_web != null || _initialising) return;
        _initialising = true;
        try
        {
            var web = new WebView2 { Visibility = Visibility.Hidden };
            if (Application.Current.Resources["BgColor"] is Color bg) web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, bg.R, bg.G, bg.B);
            _body.Children.Add(web);
            _environment ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(ConfigService.LocalDataDir, "WebView2"));
            await web.EnsureCoreWebView2Async(await _environment);
            var core = web.CoreWebView2;
            Lockdown(core);
            _themeScriptId = await core.AddScriptToExecuteOnDocumentCreatedAsync(ModuleView.ThemeScript());
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = Serve(core.Environment, e.Request.Uri);
            core.WebMessageReceived += OnMessage;
            core.NavigationCompleted += (_, _) => { web.Visibility = Visibility.Visible; _message.Visibility = Visibility.Collapsed; };
            _web = web;
            core.Navigate(Origin + "notes.html");
        }
        finally { _initialising = false; }
    }

    static readonly Dictionary<string, string> Types = new() { [".html"] = "text/html", [".js"] = "text/javascript", [".css"] = "text/css" };

    /// <summary>Only the page's own files, from inside the exe. Anything else (the network included) gets nothing.</summary>
    static CoreWebView2WebResourceResponse Serve(CoreWebView2Environment env, string uri)
    {
        if (!uri.StartsWith(Origin, StringComparison.Ordinal)) return env.CreateWebResourceResponse(null, 403, "Forbidden", "");
        var name = Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.AbsolutePath.TrimStart('/') : "";
        var stream = name.Length > 0 && !name.Contains('/') && !name.Contains("..")
            ? Assembly.GetExecutingAssembly().GetManifestResourceStream("notes/" + name)
            : null;
        if (stream == null) return env.CreateWebResourceResponse(null, 404, "Not Found", "");
        var type = Types.GetValueOrDefault(Path.GetExtension(name), "application/octet-stream");
        return env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}; charset=utf-8\r\nCache-Control: no-store");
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
                    obsidian = ObsidianMirror.Enabled,
                };
            case "read":
                return Full(S(m, "path"));
            case "search":
                return NotesStore.Search(S(m, "q")).Select(h => new { h.Path, h.Title, h.Snippet }).ToList();
            case "save":
            {
                bool force = m.TryGetProperty("force", out var f) && f.ValueKind == JsonValueKind.True;
                var (path, version, updated) = NotesStore.Save(S(m, "path"), S(m, "version"), S(m, "title"),
                    m.TryGetProperty("folder", out var fo) && fo.ValueKind == JsonValueKind.String ? fo.GetString() : null,
                    L(m, "tags"), S(m, "body"), force);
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
        };
    }
}
