#if DEBUG
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Orpheus.Helpers;
using Orpheus.Models;
using Orpheus.Services;

namespace Orpheus.Diagnostics;

/// <summary>
/// Orpheus.exe --hubkit &lt;hub-kit folder&gt; &lt;out dir&gt;: draws hub-kit's demo page in the same embedded browser modules use
/// and writes hubkit.txt plus a PNG of the page in Graphite and Paper. It checks that:
///   - the values written in hub-kit.css are exactly what Orpheus sends for Graphite and Paper;
///   - text, outlines, focus rings and sizes pass (hub-kit/check.js) in every scheme, and at a narrow width.
/// It never reads or writes your settings, and its browser profile lives in the out dir, so ORPHEUS_DATA isn't needed.
/// </summary>
public static class HubKitCheck
{
    const string Page = "https://hub-kit.example/demo.html";
    static readonly string[] Schemes = ["Graphite", "Ice", "Ember", "Acid", "Violet", "Rose", "Paper"];

    /// <summary>Returns true if everything passed.</summary>
    public static async Task<bool> RunAsync(string kitFolder, string dir)
    {
        Directory.CreateDirectory(dir);
        var log = new StringBuilder();
        bool ok = true;
        void Check(bool pass, string what)
        {
            ok &= pass;
            log.AppendLine($"{(pass ? "pass" : "FAIL")}: {what}");
        }

        var web = new WebView2();
        var window = new Window { Content = web, Width = 1240, Height = 900, ShowActivated = false, ShowInTaskbar = false, WindowStyle = WindowStyle.None };
        try
        {
            ThemeService.Apply(ThemePresets.Find("Graphite")!);
            window.Show();
            await web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, Path.GetFullPath(Path.Combine(dir, "browser"))));
            var core = web.CoreWebView2;
            core.SetVirtualHostNameToFolderMapping("hub-kit.example", Path.GetFullPath(kitFolder), CoreWebView2HostResourceAccessKind.DenyCors);
            // So :focus-visible can be checked although this window isn't the active one.
            await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", """{"enabled":true}""");
            // A scrollbar takes width from the page but isn't in the picture, which would cut off the right edge.
            await core.CallDevToolsProtocolMethodAsync("Emulation.setScrollbarsHidden", """{"hidden":true}""");
            var checkScript = await File.ReadAllTextAsync(Path.Combine(kitFolder, "check.js"));

            // 1. The page on its own, as a module looks outside Orpheus.
            await Load(core);
            var alone = new Dictionary<string, Dictionary<string, string>> { ["Graphite"] = await Variables(core) };
            await core.ExecuteScriptAsync("document.documentElement.setAttribute('data-hub-theme','light')");
            alone["Paper"] = await Variables(core);

            // 2. The same page with the theme Orpheus sends, in each scheme.
            string? script = null;
            foreach (var name in Schemes)
            {
                ThemeService.Apply(ThemePresets.Find(name)!);
                script = await EmbeddedWeb.ApplyTheme(core, script, runNow: false);
                await Load(core);

                if (alone.TryGetValue(name, out var own))
                {
                    var sent = await Variables(core);
                    var wrong = sent.Where(v => own.GetValueOrDefault(v.Key) != v.Value)
                        .Select(v => $"{v.Key}: hub-kit.css has '{own.GetValueOrDefault(v.Key)}', Orpheus sends '{v.Value}'").ToList();
                    Check(sent.Count > 50 && wrong.Count == 0, $"{name}: hub-kit.css matches the {sent.Count} variables Orpheus sends");
                    foreach (var w in wrong) log.AppendLine("      " + w);
                    await Screenshot(core, Path.Combine(dir, $"hub-kit-{name.ToLowerInvariant()}.png"));
                }

                await Problems(core, checkScript, name);
            }

            // 3. A narrow window.
            window.Width = 480;
            await Task.Delay(500);
            await Problems(core, checkScript, "Paper, 480px wide");
            await Screenshot(core, Path.Combine(dir, "hub-kit-narrow.png"));
        }
        catch (Exception ex) { Check(false, ex.ToString()); }
        log.AppendLine(ok ? "OK" : "FAILED");
        File.WriteAllText(Path.Combine(dir, "hubkit.txt"), log.ToString());
        window.Close();
        web.Dispose();
        return ok;

        async Task Problems(CoreWebView2 core, string checkScript, string where)
        {
            using var r = JsonDocument.Parse(await core.ExecuteScriptAsync(checkScript));
            if (r.RootElement.ValueKind != JsonValueKind.Object) { Check(false, $"{where}: check.js didn't run"); return; }
            var problems = r.RootElement.GetProperty("problems").EnumerateArray().Select(p => p.GetString()).ToList();
            int checks = r.RootElement.GetProperty("checked").GetInt32(), focusable = r.RootElement.GetProperty("focusable").GetInt32();
            Check(problems.Count == 0 && checks > 50 && focusable > 20,
                  $"{where}: {checks} contrast checks, {focusable} focus rings; lowest text {r.RootElement.GetProperty("lowest").GetString()}");
            foreach (var p in problems) log.AppendLine("      " + p);
        }
    }

    static async Task Load(CoreWebView2 core)
    {
        var done = new TaskCompletionSource<bool>();
        void Loaded(object? s, CoreWebView2NavigationCompletedEventArgs e) => done.TrySetResult(e.IsSuccess);
        core.NavigationCompleted += Loaded;
        core.Navigate(Page);
        var first = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(20)));
        core.NavigationCompleted -= Loaded;
        if (first != done.Task || !await done.Task) throw new InvalidOperationException("The demo page didn't load.");
        await Task.Delay(400); // fonts and the menu's opening animation
    }

    /// <summary>The value the page ends up with for every variable Orpheus sends.</summary>
    static async Task<Dictionary<string, string>> Variables(CoreWebView2 core)
    {
        var json = EmbeddedWeb.ThemeScript();
        int from = json.IndexOf('{', json.IndexOf("const t=", StringComparison.Ordinal));
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json[from..]));
        using var theme = JsonDocument.ParseValue(ref reader);
        var names = theme.RootElement.GetProperty("vars").EnumerateObject().Select(p => p.Name).ToArray();
        var result = await core.ExecuteScriptAsync(
            "(()=>{const s=getComputedStyle(document.documentElement);return Object.fromEntries(" + JsonSerializer.Serialize(names) +
            ".map(n=>[n,s.getPropertyValue(n).trim()]))})()");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(result)!;
    }

    /// <summary>The whole page, not just the part that fits in the window.</summary>
    static async Task Screenshot(CoreWebView2 core, string file)
    {
        var result = await core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", """{"format":"png","captureBeyondViewport":true}""");
        using var doc = JsonDocument.Parse(result);
        await File.WriteAllBytesAsync(file, doc.RootElement.GetProperty("data").GetBytesFromBase64());
    }
}
#endif
