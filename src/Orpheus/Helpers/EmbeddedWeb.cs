using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Orpheus.Services;

namespace Orpheus.Helpers;

/// <summary>
/// What the embedded browsers (Claude chat, Notes, module pages) share: one WebView2 environment and profile,
/// pages served from inside the exe, and Orpheus's theme handed to the page.
/// </summary>
public static class EmbeddedWeb
{
    static Task<CoreWebView2Environment>? _environment;

    /// <summary>The one browser environment (profile in LocalDataDir\WebView2), created on first use.</summary>
    public static Task<CoreWebView2Environment> Environment() =>
        _environment ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(ConfigService.LocalDataDir, "WebView2"));

    /// <summary>Paints the browser in a theme colour (a Color or brush resource) so it doesn't flash white while loading.</summary>
    public static void SetBackground(WebView2 web, string resourceKey)
    {
        Color? c = Application.Current.Resources[resourceKey] switch
        {
            Color col => col,
            SolidColorBrush b => b.Color,
            _ => null,
        };
        if (c is { } v) web.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, v.R, v.G, v.B);
    }

    static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html", [".js"] = "text/javascript", [".css"] = "text/css",
    };

    /// <summary>
    /// Serves a file embedded in the exe under <paramref name="resourceFolder"/> ("claude", "notes") for a request to
    /// <paramref name="origin"/>. Only top-level file names are served; anything else (the network included) gets nothing.
    /// </summary>
    public static CoreWebView2WebResourceResponse Serve(CoreWebView2Environment env, string uri, string origin, string resourceFolder)
    {
        if (!uri.StartsWith(origin, StringComparison.Ordinal)) return env.CreateWebResourceResponse(null, 403, "Forbidden", "");
        var name = Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.AbsolutePath.TrimStart('/') : "";
        var stream = name.Length > 0 && !name.Contains('/') && !name.Contains("..")
            ? Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceFolder + "/" + name)
            : null;
        if (stream == null) return env.CreateWebResourceResponse(null, 404, "Not Found", "");
        var type = Types.GetValueOrDefault(Path.GetExtension(name), "application/octet-stream");
        return env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}; charset=utf-8\r\nCache-Control: no-store");
    }

    // -- Orpheus theme -----------------------------------------------------------------------------------
    // Pages get Orpheus's colours as CSS custom properties on <html> (--hub-bg, --hub-surface,
    // --hub-surface-alt, --hub-line, --hub-text, --hub-subtext, --hub-accent, --hub-accent-soft,
    // --hub-on-accent, --hub-radius, --hub-radius-small, --hub-font), data-hub-theme="dark|light", and a
    // "hubtheme" event on window when they change. Since design version 1 they also get the design-language
    // tokens from DesignTokens (spacing, type, motion, depth, status colours) and data-hub-design (now "2", which added track, text-2, faint, hover-solid and accent-glow). Only colours and sizes are passed, never data. A page
    // that doesn't use them is unaffected.

    /// <summary>
    /// Gives the page the current theme: pages loaded from now on get it before anything is drawn (no flash of the
    /// page's own colours), and with <paramref name="runNow"/> the page that's open changes straight away.
    /// Pass the id this returned last time, so the old theme script is replaced rather than stacked.
    /// </summary>
    public static async Task<string?> ApplyTheme(CoreWebView2 core, string? previousScriptId, bool runNow)
    {
        var script = ThemeScript();
        var id = previousScriptId;
        try
        {
            if (id != null) { core.RemoveScriptToExecuteOnDocumentCreated(id); id = null; }
            id = await core.AddScriptToExecuteOnDocumentCreatedAsync(script);
            if (runNow) await core.ExecuteScriptAsync(script);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException) { }
        return id;
    }

    /// <summary>"Georgia, Segoe UI Variable Text, Segoe UI" as a CSS font-family list, each name quoted.</summary>
    public static string CssFontList(string families)
    {
        var names = families.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.Replace("\"", "").Replace("\\", "")).Where(n => n.Length > 0)
            .Concat(new[] { "Segoe UI Variable Text", "Segoe UI" })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n => $"\"{n}\"");
        return string.Join(", ", names) + ", system-ui, sans-serif";
    }

    /// <summary>A script that applies the current theme to the page.</summary>
    public static string ThemeScript()
    {
        var r = Application.Current.Resources;
        static string Hex(object? o) => o is SolidColorBrush b ? $"#{b.Color.R:X2}{b.Color.G:X2}{b.Color.B:X2}" : "";
        static string Rgba(object? o) => o is SolidColorBrush b
            ? $"rgba({b.Color.R},{b.Color.G},{b.Color.B},{(b.Color.A / 255.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})" : "";
        var bg = r["BgColor"] is Color c ? c : Colors.Black;
        double radius = r["Radius"] is CornerRadius cr ? cr.TopLeft : 8;
        double small = r["RadiusSmall"] is CornerRadius cs ? cs.TopLeft : 5;
        string font = r["HubFont"] is FontFamily f ? f.Source : Models.ThemePresets.DefaultFont;
        var vars = new Dictionary<string, string>
        {
            ["--hub-bg"] = $"#{bg.R:X2}{bg.G:X2}{bg.B:X2}",
            ["--hub-surface"] = Hex(r["SurfaceSolidBrush"]),
            ["--hub-surface-alt"] = Hex(r["SurfaceAltBrush"]),
            ["--hub-line"] = Hex(r["LineBrush"]),
            ["--hub-text"] = Hex(r["TextBrush"]),
            ["--hub-subtext"] = Hex(r["SubTextBrush"]),
            ["--hub-accent"] = Hex(r["AccentBrush"]),
            ["--hub-accent-soft"] = Rgba(r["AccentSoftBrush"]),
            ["--hub-on-accent"] = Hex(r["OnAccentBrush"]),
            ["--hub-radius"] = $"{radius:0}px",
            ["--hub-radius-small"] = $"{small:0}px",
            ["--hub-font"] = CssFontList(font),
        };
        string mode = ThemeService.Luminance(bg) > 0.5 ? "light" : "dark";

        // The design language (docs/design-language.md): spacing, type, motion, depth and a few derived colours.
        static Color Col(object? o, Color fallback) => o is SolidColorBrush b ? b.Color : fallback;
        var surface = Col(r["SurfaceSolidBrush"], bg);
        var derived = DesignTokens.ForTheme(bg, surface, Col(r["LineBrush"], Colors.Gray), Col(r["TextBrush"], Colors.White),
                                            Col(r["AccentBrush"], Colors.CornflowerBlue), radius, mode == "light");
        foreach (var (k, v) in DesignTokens.Fixed) vars[k] = v;
        foreach (var (k, v) in derived) vars[k] = v;

        // Design version 2: the theme's own values for roles the Instrument schemes set (older themes get
        // them worked out by ThemeService), so pages match Orpheus exactly.
        vars["--hub-line-strong"] = Hex(r["LineStrongBrush"]);
        vars["--hub-danger"] = Hex(r["DangerBrush"]);
        vars["--hub-success"] = Hex(r["SuccessBrush"]);
        vars["--hub-warning"] = Hex(r["WarningBrush"]);
        vars["--hub-track"] = Hex(r["TrackBrush"]);
        vars["--hub-hover-solid"] = Hex(r["HoverSolidBrush"]);
        vars["--hub-text-2"] = Hex(r["Text2Brush"]);
        vars["--hub-faint"] = Hex(r["FaintBrush"]);
        vars["--hub-accent-glow"] = Rgba(r["AccentGlowBrush"]);

        int design = DesignTokens.Version;
        string json = JsonSerializer.Serialize(new { mode, design, vars });
        // At document creation <html> may not exist yet, so wait for it.
        return "(()=>{const t=" + json + ";const go=()=>{const r=document.documentElement;if(!r)return false;" +
               "for(const[k,v] of Object.entries(t.vars)){if(v)r.style.setProperty(k,v);}" +
               "r.setAttribute('data-hub-theme',t.mode);r.setAttribute('data-hub-design',String(t.design));window.__hubTheme=t;" +
               "try{window.dispatchEvent(new CustomEvent('hubtheme',{detail:t}));}catch(e){}return true;};" +
               "if(!go()){const o=new MutationObserver(()=>{if(go())o.disconnect();});o.observe(document,{childList:true});" +
               "document.addEventListener('DOMContentLoaded',go,{once:true});}})();";
    }
}
