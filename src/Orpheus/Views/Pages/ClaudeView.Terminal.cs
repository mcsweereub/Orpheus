using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Orpheus.Helpers;
using Orpheus.Interop;
using Orpheus.Services;

namespace Orpheus.Views.Pages;

/// <summary>The terminal page inside the card: dictation, the browser it runs in, and its colours.</summary>
public sealed partial class ClaudeView
{
    // ---------- dictation ----------

    /// <summary>Puts the cursor in the message box and opens Windows voice typing (Win+H) there.</summary>
    /// <summary>Opens Windows voice typing in whatever text box has the focus.</summary>
    internal static void OpenVoiceTyping()
    {
        Native.keybd_event(Native.VK_LWIN, 0, 0, UIntPtr.Zero);
        Native.keybd_event(Native.VK_H, 0, 0, UIntPtr.Zero);
        Native.keybd_event(Native.VK_H, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
        Native.keybd_event(Native.VK_LWIN, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
    }

    async void StartDictation(string? prefix = null)
    {
        if (prefix != null && !_input.Text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            _input.Text = prefix + _input.Text;
        _input.Focus();
        Keyboard.Focus(_input);
        _input.CaretIndex = _input.Text.Length;
        // Let the click finish and focus settle, or voice typing opens without a text box to type into.
        await Task.Delay(80);
        OpenVoiceTyping();
    }

    void WriteNote(string text) => Post(new { t = "o", d = $"\r\n\x1b[2m{text}\x1b[0m\r\n" });

    // ---------- browser ----------

    async Task EnsureWebView()
    {
        if (_web != null || _initialising) { while (_initialising) await Task.Delay(50); return; }
        _initialising = true;
        try
        {
            _cover.Busy("Opening the chat…");
            var web = new WebView2 { Visibility = Visibility.Hidden, Margin = new Thickness(1) };
            EmbeddedWeb.SetBackground(web, "SurfaceBrush");
            _cardBody.Children.Insert(0, web);
            await web.EnsureCoreWebView2Async(await EmbeddedWeb.Environment());
            var core = web.CoreWebView2;
            Lockdown(core);
            core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) => e.Response = EmbeddedWeb.Serve(core.Environment, e.Request.Uri, Origin, "claude");
            core.WebMessageReceived += OnMessage;
            _web = web;
            LoadPage();
        }
        finally { _initialising = false; }
    }

    void LoadPage()
    {
        if (_web?.CoreWebView2 != null) _cover.Load(_web, "the chat", () => Origin + "chat.html");
    }

    void Lockdown(CoreWebView2 core)
    {
        var s = core.Settings;
        s.AreHostObjectsAllowed = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.AreDefaultContextMenusEnabled = false;
        s.IsZoomControlEnabled = false;
#if !DEBUG
        s.AreDevToolsEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
#endif
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(Origin)) e.Cancel = true; };
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => { e.Handled = true; OpenLink(e.Uri); };
        core.PermissionRequested += (_, e) =>
            e.State = e.PermissionKind == CoreWebView2PermissionKind.ClipboardRead && e.Uri.StartsWith(Origin)
                ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        core.ProcessFailed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            _pageReady = false;
            _cover.Say("The chat view stopped working", "The embedded browser crashed. Claude Code is still running.", ("Reload", LoadPage));
        });
    }

    void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin)) return;
        JsonElement m;
        try { m = JsonDocument.Parse(e.WebMessageAsJson).RootElement; } catch (JsonException) { return; }
        switch (m.TryGetProperty("t", out var t) ? t.GetString() : null)
        {
            case "ready":
                _pageReady = true;
                SendTheme();
                if (_session == null) StartSession(ConfigService.Current.Claude.ContinueLast);
                break;
            case "i":
                var d = m.GetProperty("d").GetString() ?? "";
                if (_session == null) { if (d.Contains('\r')) { Post(new { t = "clear" }); StartSession(ConfigService.Current.Claude.ContinueLast); } }
                else _session.Write(d);
                break;
            case "r":
                _cols = (short)Math.Clamp(m.GetProperty("cols").GetInt32(), 20, 500);
                _rows = (short)Math.Clamp(m.GetProperty("rows").GetInt32(), 5, 300);
                _session?.Resize(_cols, _rows);
                break;
            case "link":
                OpenLink(m.GetProperty("url").GetString() ?? "");
                break;
        }
    }

    static void OpenLink(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") Launcher.OpenWebPage(u.AbsoluteUri);
    }

    void Post(object message)
    {
        if (!_pageReady || _web?.CoreWebView2 == null) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(message)); } catch (InvalidOperationException) { }
    }

    void Flush()
    {
        if (!_pageReady) return;
        string text;
        lock (_gate)
        {
            if (_pending.Length == 0) { if (_session == null) _flush.Stop(); return; }
            text = _pending.ToString();
            _pending.Clear();
        }
        Post(new { t = "o", d = text });
    }

    // ---------- theme ----------

    static Color? TryColor(string key) => Application.Current.Resources[key] switch
    {
        SolidColorBrush b => b.Color,
        Color c => c,
        _ => null,
    };

    static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    static string Hexa(Color c, byte a) => $"#{c.R:X2}{c.G:X2}{c.B:X2}{a:X2}";

    void SendTheme()
    {
        var bg = TryColor("SurfaceBrush") ?? Color.FromRgb(30, 30, 30);
        var fg = TryColor("TextBrush") ?? Colors.White;
        var accent = TryColor("AccentBrush") ?? Color.FromRgb(0x7c, 0x9c, 0xff);
        var sub = TryColor("SubTextBrush") ?? Colors.Gray;
        if (_web != null) _web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, bg.R, bg.G, bg.B);
        bool dark = (0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B) < 140;

        // Softer ANSI colours tuned for each background, so Claude Code's diffs and highlights stay readable.
        var p = dark
            ? new[] { "#3b3f4a", "#f07178", "#a6da95", "#eed49f", "#8aadf4", "#c6a0f6", "#8bd5ca", "#cad3f5",
                      "#5b6078", "#ff8a92", "#b8f0a6", "#ffe0a8", "#a3c0ff", "#dcb8ff", "#a6eee2", "#ffffff" }
            : new[] { "#4c4f69", "#d20f39", "#2f8a1e", "#b06d00", "#1e66f5", "#8839ef", "#127f8a", "#6c6f85",
                      "#7c7f93", "#e64553", "#40a02b", "#df8e1d", "#4f86f7", "#a05df2", "#179299", "#4c4f69" };
        var theme = new Dictionary<string, string>
        {
            ["background"] = Hex(bg), ["foreground"] = Hex(fg), ["cursor"] = Hex(accent), ["cursorAccent"] = Hex(bg),
            ["selectionBackground"] = Hexa(accent, 0x55),
            ["black"] = p[0], ["red"] = p[1], ["green"] = p[2], ["yellow"] = p[3], ["blue"] = p[4], ["magenta"] = p[5], ["cyan"] = p[6], ["white"] = p[7],
            ["brightBlack"] = p[8], ["brightRed"] = p[9], ["brightGreen"] = p[10], ["brightYellow"] = p[11],
            ["brightBlue"] = p[12], ["brightMagenta"] = p[13], ["brightCyan"] = p[14], ["brightWhite"] = p[15],
        };
        _ = PostTheme(new { t = "theme", theme, thumb = Hexa(sub, 0x66), font = EmbeddedWeb.CssFontList(HubFonts.Numbers(ConfigService.Current.Theme), mono: true) });
    }

    /// <summary>Makes Orpheus's fonts available to the page first, so the terminal can measure the one it's about to use.</summary>
    async Task PostTheme(object message)
    {
        try { if (_web?.CoreWebView2 is { } core) await core.ExecuteScriptAsync(EmbeddedWeb.ThemeScript()); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ObjectDisposedException) { return; }
        Post(message);
    }
}
