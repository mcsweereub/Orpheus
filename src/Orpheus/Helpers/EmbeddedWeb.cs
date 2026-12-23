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

    static bool _forgotten;

    /// <summary>
    /// Once per run, drops the browser's saved copies of module pages (not their storage). A module often gets the same
    /// port again, so without this an updated module could go on showing its old page.
    /// </summary>
    public static async Task ForgetSavedPages(CoreWebView2 core)
    {
        if (_forgotten) return;
        _forgotten = true;
        try { await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache); }
        catch (Exception) { /* only a cache: the page still opens */ }
    }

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
        [".ttf"] = "font/ttf",
    };

    /// <summary>
    /// Serves a file embedded in the exe under <paramref name="resourceFolder"/> ("claude", "notes") for a request to
    /// <paramref name="origin"/>. Only top-level file names are served; anything else (the network included) gets nothing.
    /// </summary>
    public static CoreWebView2WebResourceResponse Serve(CoreWebView2Environment env, string uri, string origin, string resourceFolder)
    {
        if (!uri.StartsWith(origin, StringComparison.Ordinal)) return env.CreateWebResourceResponse(null, 403, "Forbidden", "");
        var name = Uri.TryCreate(uri, UriKind.Absolute, out var u) ? u.AbsolutePath.TrimStart('/') : "";
        if (name.StartsWith(HubFonts.WebFolder, StringComparison.Ordinal)) return ServeFont(env, name[HubFonts.WebFolder.Length..]);
        var stream = name.Length > 0 && !name.Contains('/') && !name.Contains("..")
            ? Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceFolder + "/" + name)
            : null;
        if (stream == null) return env.CreateWebResourceResponse(null, 404, "Not Found", "");
        var type = Types.GetValueOrDefault(Path.GetExtension(name), "application/octet-stream");
        return env.CreateWebResourceResponse(stream, 200, "OK", $"Content-Type: {type}; charset=utf-8\r\nCache-Control: no-store");
    }

    /// <summary>One of Orpheus's own fonts. Module pages ask for these on their own origin (see <see cref="AddFonts"/>).</summary>
    static CoreWebView2WebResourceResponse ServeFont(CoreWebView2Environment env, string file) =>
        HubFonts.Open(file) is { } s
            ? env.CreateWebResourceResponse(s, 200, "OK", "Content-Type: font/ttf\r\nCache-Control: max-age=86400")
            : env.CreateWebResourceResponse(null, 404, "Not Found", "");

    /// <summary>Answers a page's /__hub-fonts/ requests from inside the exe; every other request goes to the page's server as usual.</summary>
    public static void AddFonts(CoreWebView2 core)
    {
        core.AddWebResourceRequestedFilter("*/" + HubFonts.WebFolder + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var u) || !u.AbsolutePath.StartsWith("/" + HubFonts.WebFolder, StringComparison.Ordinal)) return;
            e.Response = ServeFont(core.Environment, u.AbsolutePath[(1 + HubFonts.WebFolder.Length)..]);
        };
    }

    // -- Orpheus theme -----------------------------------------------------------------------------------
    // Pages get Orpheus's colours as CSS custom properties on <html> (--hub-bg, --hub-surface,
    // --hub-surface-alt, --hub-line, --hub-text, --hub-subtext, --hub-accent, --hub-accent-soft,
    // --hub-on-accent, --hub-radius, --hub-radius-small, --hub-font), data-hub-theme="dark|light", and a
    // "hubtheme" event on window when they change. Since design version 1 they also get the design-language
    // tokens from DesignTokens (spacing, type, motion, depth, status colours) and data-hub-design (now "3": 2 added track, text-2, faint, hover-solid and
    // accent-glow; 3 added accent-2, accent-gradient, chart-1 to chart-3 and font-heading, and the font files). Only colours and sizes are passed, never data. A page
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
    public static string CssFontList(string families, bool mono = false)
    {
        var names = families.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.Replace("\"", "").Replace("\\", "")).Where(n => n.Length > 0)
            .Concat(mono ? new[] { "Cascadia Mono", "Cascadia Code", "Consolas" } : new[] { "Segoe UI Variable Text", "Segoe UI" })
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(n => $"\"{n}\"");
        return string.Join(", ", names) + (mono ? ", ui-monospace, monospace" : ", system-ui, sans-serif");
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
        var names = r["HubFontNames"] as string[] ?? [Models.ThemePresets.DefaultFont, Models.ThemePresets.DefaultHeadingFont, Models.ThemePresets.DefaultNumberFont];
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
            ["--hub-font"] = CssFontList(names[0]),
            ["--hub-font-heading"] = CssFontList(names[1]),
            ["--hub-font-mono"] = CssFontList(names[2], mono: true),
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

        // Design version 3: a second accent and graph colours that can be told apart.
        vars["--hub-accent-2"] = Hex(r["Accent2Brush"]);
        vars["--hub-accent-3"] = Hex(r["Accent3Brush"]);
        vars["--hub-bg-effect"] = r["BgEffect"] as string ?? "none";
        vars["--hub-bg-strength"] = (r["BgEffectStrength"] is double st ? st : 0.11).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        vars["--hub-accent-gradient"] = "linear-gradient(135deg, var(--hub-accent), var(--hub-accent-2))";
        vars["--hub-chart-1"] = Hex(r["Chart1Brush"]);
        vars["--hub-chart-2"] = Hex(r["Chart2Brush"]);
        vars["--hub-chart-3"] = Hex(r["Chart3Brush"]);
        var fonts = names.Select(HubFonts.Find).OfType<HubFont>().Distinct()
            .SelectMany(f => f.Files().Select(x => new { name = f.Name, file = x.File, weight = x.Weight >= 600 ? "600 900" : "100 500" }));

        int design = DesignTokens.Version;
        string json = JsonSerializer.Serialize(new { mode, design, vars, fonts });
        // At document creation <html> may not exist yet, so wait for it.
        return "(()=>{const t=" + json + ";const go=()=>{const r=document.documentElement;if(!r)return false;" +
               "for(const[k,v] of Object.entries(t.vars)){if(v)r.style.setProperty(k,v);}" +
               "if(/^https?:$/.test(location.protocol)){const h=window.__hubFonts||(window.__hubFonts=new Set());for(const f of t.fonts){if(h.has(f.file))continue;h.add(f.file);" +
               "try{const x=new FontFace(f.name,'url(/__hub-fonts/'+f.file+')',{weight:f.weight,display:'swap'});document.fonts.add(x);}catch(e){}}}" +
               "r.setAttribute('data-hub-theme',t.mode);r.setAttribute('data-hub-design',String(t.design));window.__hubTheme=t;" +
               "try{window.dispatchEvent(new CustomEvent('hubtheme',{detail:t}));}catch(e){}return true;};" +
               "if(!go()){const o=new MutationObserver(()=>{if(go())o.disconnect();});o.observe(document,{childList:true});" +
               "document.addEventListener('DOMContentLoaded',go,{once:true});}})();";
    }
}
