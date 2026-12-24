#if DEBUG
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orpheus.Interop;
using Orpheus.Models;
using Orpheus.Services;

namespace Orpheus.Diagnostics;

/// <summary>
/// Developer checks. Not shown in the UI:
///   Orpheus.exe --selftest &lt;dir&gt;   exercise services and write a report + sample icons
///   Orpheus.exe --capture &lt;dir&gt;    render each page to PNG and exit
/// Add --data &lt;folder&gt; (or set ORPHEUS_DATA) to use a scratch folder and keep your real settings untouched.
/// </summary>
public static class DevTools
{
    /// <summary>
    /// --moduletest &lt;moduleFolder&gt; &lt;outDir&gt;: manifest validation cases, then a real start of the module's
    /// backend: health, token enforcement, page URL shape, and a clean stop (process tree gone, port free).
    /// </summary>
    public static async Task ModuleTestAsync(string moduleFolder, string dir)
    {
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        void Log(string s) => sb.AppendLine(s);
        void Check(bool ok, string what) => Log($"{(ok ? "pass" : "FAIL")}: {what}");

        try
        {
            ConfigService.Load();

            // --- manifest validation: each bad manifest must be rejected ---
            var bad = new Dictionary<string, string>
            {
                ["token on command line"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe","{token}"]},"ui":{"iframe":{"path":"/"}}}""",
                ["project outside folder"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","project":"..","command":["x.exe"]},"ui":{"iframe":{"path":"/"}}}""",
                ["token before #"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe"]},"ui":{"iframe":{"path":"/?t={token}"}}}""",
                ["protected env PATH"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe"],"env":{"PATH":"x"}},"ui":{"iframe":{"path":"/"}}}""",
                ["uv kind not uv"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"python-uv","command":["cmd.exe","/c","x"]},"ui":{"iframe":{"path":"/"}}}""",
                ["bad id"] = """{"manifestVersion":1,"id":"../x","name":"T","backend":{"kind":"exe","command":["x.exe"]},"ui":{"iframe":{"path":"/"}}}""",
                ["no iframe ui"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe"]},"ui":{}}""",
                ["unknown kind"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"powershell","command":["x"]},"ui":{"iframe":{"path":"/"}}}""",
            };
            foreach (var (name, json) in bad)
            {
                var f = Path.Combine(dir, "bad-" + string.Concat(name.Where(char.IsLetter)));
                Directory.CreateDirectory(f);
                File.WriteAllText(Path.Combine(f, Modules.ModuleManifest.FileName), json);
                try { Modules.ModuleManifest.Load(f); Check(false, $"rejects manifest: {name}"); }
                catch (InvalidDataException ex) { Check(true, $"rejects manifest: {name} ({ex.Message})"); }
            }

            // --- real module ---
            var m = Modules.ModuleManifest.Load(moduleFolder);
            Log($"Manifest ok: {m.Id} '{m.Name}' kind={m.Kind} cmd={m.CommandDisplay} ui={m.UiPath}");
            var entry = new ModuleEntry { Id = m.Id, Name = m.Name, Folder = m.ModuleFolder, ApprovedHash = "different" };
            var host = new Modules.ModuleHost(entry);

            bool asked = false;
            await host.StartAsync(_ => { asked = true; return false; });
            Check(asked && host.State == Modules.ModuleState.Failed, "changed manifest asks for approval and doesn't run when declined");

            entry.ApprovedHash = m.Hash;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await host.StartAsync(_ => throw new InvalidOperationException("should not ask"));
            Log($"Start: state={host.State} port={host.Port} after {sw.Elapsed.TotalSeconds:0.0}s {host.Message}");
            Check(host.State == Modules.ModuleState.Running, "backend starts and passes its health check");

            if (host.State == Modules.ModuleState.Running)
            {
                var page = host.PageUri!;
                Check(!page.Query.Contains(host.Token) && page.Fragment.Contains(host.Token) && host.Token.Length >= 16,
                      $"token only in the URL fragment ({page.GetLeftPart(UriPartial.Path)}#token=…)");

                using var http = new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler { UseProxy = false });
                var noToken = await http.GetAsync(host.Origin + "/api/status");
                Check((int)noToken.StatusCode == 401, $"API refuses calls without the token ({(int)noToken.StatusCode})");
                var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, host.Origin + "/api/status");
                req.Headers.Add("X-Hub-Token", host.Token);
                var withToken = await http.SendAsync(req);
                Check(withToken.IsSuccessStatusCode, $"API accepts calls with the token ({(int)withToken.StatusCode})");
                var html = await http.GetAsync(host.Origin + "/");
                Check(html.IsSuccessStatusCode, $"UI page is served ({(int)html.StatusCode})");

                Log($"Memory: {host.MemoryMb()} MB");
                int port = host.Port;
                host.Stop();
                await Task.Delay(1500);
                bool portFree;
                try { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port); l.Start(); l.Stop(); portFree = true; }
                catch { portFree = false; }
                Check(host.State == Modules.ModuleState.Stopped && portFree, "stop ends the backend and frees its port");

                sw.Restart();
                await host.StartAsync(_ => throw new InvalidOperationException("should not ask"));
                Check(host.State == Modules.ModuleState.Running, $"starts again, with nothing to prepare this time ({sw.Elapsed.TotalSeconds:0.0} s)");
                host.Stop();
                if (m.Kind != "exe") Check(File.ReadAllLines(host.LogPath).Last(l => l.Contains("[hub] Command:")).EndsWith("(started directly)"), "started directly, without uv or dotnet beside it");
            }
            Log("DONE");
        }
        catch (Exception ex) { Log("FAILED: " + ex); }
        File.WriteAllText(Path.Combine(dir, "moduletest.txt"), sb.ToString());
    }

    /// <summary>Captures a window including WebView2 content (which RenderTargetBitmap can't see).</summary>
    public static void CaptureScreen(Window w, string file)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        GetWindowRect(hwnd, out var r);
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(mem, bmp);
        PrintWindow(hwnd, mem, 2 /* PW_RENDERFULLCONTENT */);
        SelectObject(mem, old);
        var src = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        SavePng(src, file);
        DeleteObject(bmp);
        DeleteDC(mem);
        ReleaseDC(IntPtr.Zero, screen);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }
    static string WinSize(IntPtr h) { GetWindowRect(h, out var r); GetClientRect(h, out var c); return $"{r.Right - r.Left}x{r.Bottom - r.Top} (client {c.Right}x{c.Bottom})"; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int w, int h);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    public static void SelfTest(string dir)
    {
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        void Log(string s) => sb.AppendLine(s);

        try
        {
            ConfigService.Load();
            Log($"Config: {ConfigService.FilePath} apps={ConfigService.Current.Apps.Count} widgets={ConfigService.Current.Widgets.Count}");
            ConfigService.Save();
            var reparsed = ConfigService.Parse(File.ReadAllText(ConfigService.FilePath));
            Log($"Round-trip: apps={reparsed?.Apps.Count} widgets={reparsed?.Widgets.Count}");

            ThemeService.Apply(ConfigService.Current.Theme);
            Log("Theme applied: " + ConfigService.Current.Theme.Name);

            foreach (var app in ConfigService.Current.Apps)
            {
                var icon = IconService.GetIcon(app);
                Log($"Icon {app.Name}: {(icon == null ? "none" : $"{icon.Width}x{icon.Height}")} resolve={PathUtil.Resolve(app.Path)}");
                if (icon is BitmapSource bs) SavePng(bs, Path.Combine(dir, $"icon-{Safe(app.Name)}.png"));
            }

            var scanned = AppScanner.ScanAsync().GetAwaiter().GetResult();
            Log($"Scanned apps: {scanned.Count}");
            foreach (var s in scanned.Take(15)) Log($"  {s.Name} -> {s.Path}");
            var store = scanned.FirstOrDefault(s => s.Path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase));
            if (store != null)
            {
                var icon = IconService.GetShellIcon(store.Path, 96);
                Log($"Shell icon {store.Name}: {(icon == null ? "none" : "ok")}");
                if (icon is BitmapSource bs) SavePng(bs, Path.Combine(dir, $"icon-shell-{Safe(store.Name)}.png"));
            }

            Services.Programs.Read(restart: true);
            var spin = System.Diagnostics.Stopwatch.StartNew();
            while (spin.ElapsedMilliseconds < 1000) { } // one core flat out, so this program must show up with about 1/cores
            spin.Restart();
            var busy = Services.Programs.Read();
            long took = spin.ElapsedMilliseconds;
            var me = busy?.ByCpu.FirstOrDefault(r => r.Name.Contains("Orpheus", StringComparison.OrdinalIgnoreCase));
            Log($"Programs ({took} ms, expect Orpheus near {100.0 / Environment.ProcessorCount:F1}%): total {busy?.Cpu}%, memory {busy?.Mem}%, Orpheus {me?.Cpu}% {me?.Mb} MB");
            foreach (var r in busy?.ByCpu ?? []) Log($"  {r.Name}: {r.Cpu}% {r.Mb} MB");
            foreach (var r in busy?.ByMem ?? []) Log($"  by memory, {r.Name}: {r.Mb} MB");

            Native.GetSystemTimes(out var idle, out var k, out var u);
            var m = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
            Native.GlobalMemoryStatusEx(ref m);
            Log($"System: idle={idle} kernel={k} memLoad={m.dwMemoryLoad}% total={m.ullTotalPhys / 1024 / 1024} MB");
            // Path safety: remote paths must be flagged, local ones not, and icon lookups must refuse remote paths.
            var cases = new (string Path, bool Remote)[]
            {
                (@"\\attacker\share\x.ico", true), ("//attacker/share/x.png", true), (@"\\?\UNC\host\s\a.exe", true),
                ("file://attacker/share/x.png", true), (@"file:///C:/Windows/notepad.exe", false),
                (@"C:\Windows\notepad.exe", false), ("notepad", false), ("%SystemRoot%\\notepad.exe", false),
            };
            foreach (var (p, remote) in cases)
            {
                bool got = PathSafety.IsRemote(p);
                Log($"PathSafety {(got == remote ? "pass" : "FAIL")}: {p} remote={got}");
            }
            bool iconRefused = IconService.GetShellIcon(@"\\attacker\share\app.exe") == null &&
                               IconService.GetShellIcon("shell:NetworkPlacesFolder") == null &&
                               PathUtil.Resolve(@"\\attacker\share\app.exe") == null;
            Log($"Remote icon/resolve refused: {(iconRefused ? "pass" : "FAIL")}");

            // Themes. A settings file from before the two-accent look (Version 1) is upgraded once: a theme from the list gets
            // its new colours, your own look is kept in the saved themes, and the background you chose stays.
            void Check(bool ok, string what) => Log($"{(ok ? "pass" : "FAIL")}: {what}");
            var ember = ThemePresets.All[0];
            var oldG = ConfigService.Parse("""{"Version":1,"Theme":{"Name":"Graphite","Background":"#161616","Surface":"#1F1F1F","Text":"#EDEDED","Accent":"#E5E5E5","FontFamily":"Segoe UI","BackgroundEffect":"helix2"}}""")!;
            Check(oldG.Theme.SameColorsAs(ThemePresets.Find("Graphite")!) && oldG.Theme.HeadingFont == ThemePresets.DefaultHeadingFont && oldG.Theme.BackgroundEffect == "helix2" && oldG.CustomThemes.Count == 0, "old Graphite gets the new Graphite and fonts, and keeps its background");
            var own = ConfigService.Parse("""{"Version":1,"Theme":{"Name":"Custom","Background":"#0A0708","Accent":"#F43F5E","FontFamily":"Georgia"},"CustomThemes":[{"Name":"Mine","Accent":"#00FF00","FontFamily":"Georgia"}]}""")!;
            Check(own.Theme.SameColorsAs(ember) && own.Version == HubConfig.CurrentVersion, "a custom look moves to Ember");
            Check(own.CustomThemes.Any(t => t is { Name: "Previous look", Accent: "#F43F5E", FontFamily: "Georgia", HeadingFont: null, Accent2: null }), "and is kept as \"Previous look\"");
            Check(own.CustomThemes.Any(t => t is { Name: "Mine", Accent: "#00FF00", HeadingFont: null }), "saved themes keep their colours and one font");
            var again = ConfigService.Parse(System.Text.Json.JsonSerializer.Serialize(new HubConfig { Version = 2, Theme = new ThemeSettings { Name = "Custom", Accent = "#123456" } }))!;
            Check(again.Theme.Accent == "#123456" && again.CustomThemes.Count == 0, "the upgrade only happens once");
            Check(Defaults.Create() is { Version: HubConfig.CurrentVersion, Theme: { Name: "Ember", BackgroundEffect: "none" } }, "a new install is Ember with no effect");
            Color Col(string? h) => ThemeService.ParseColor(h, Colors.Magenta);
            foreach (var p in ThemePresets.All)
            {
                ThemeService.Apply(p);
                Color R(string k) => ((SolidColorBrush)Application.Current.Resources[k]).Color;
                var (a, b, c, bg) = (R("Chart1Brush"), R("Chart2Brush"), R("Chart3Brush"), Col(p.Surface));
                Check(new[] { (a, b), (b, c), (a, c) }.All(x => Helpers.ChartColors.Apart(x.Item1, x.Item2) >= 1) && new[] { a, b, c }.All(x => Helpers.DesignTokens.Contrast(x, bg) >= 3), $"{p.Name}: three graph colours that can be told apart ({ThemeService.ToHex(a)} {ThemeService.ToHex(b)} {ThemeService.ToHex(c)})");
                Check(Math.Min(Helpers.DesignTokens.Contrast(R("OnAccentBrush"), R("AccentBrush")), Helpers.DesignTokens.Contrast(R("OnAccentBrush"), R("Accent2Brush"))) >= 4.5, $"{p.Name}: text on the accent blend is readable");
                Check(Helpers.DesignTokens.Contrast(R("Accent3Brush"), Col(p.Background)) >= 6, $"{p.Name}: the headline colour is readable ({ThemeService.ToHex(R("Accent3Brush"))})");
                File.WriteAllText(Path.Combine(dir, $"theme-{p.Name}.js"), Helpers.EmbeddedWeb.ThemeScript());
            }
            // Themes people make: any two accents must still give usable graph colours.
            var rnd = new Random(4);
            int poor = 0;
            for (int i = 0; i < 400; i++)
            {
                Color Any() => Color.FromRgb((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
                bool light = i % 4 == 0;
                var bg = light ? Colors.White : Color.FromRgb(0x13, 0x0E, 0x0C);
                var (a, b, c) = Helpers.ChartColors.Derive(Any(), Any(), bg, light);
                if (new[] { (a, b), (b, c), (a, c) }.Any(x => Helpers.ChartColors.Apart(x.Item1, x.Item2) < 1)) poor++;
            }
            Check(poor == 0, $"graph colours for 400 random accent pairs ({poor} too close)");
            // The focal colour: whatever is picked, it's shown inside the rule (120 to 240 degrees from the accent) and readable.
            int off = 0, dim = 0, moved = 0, few = 0;
            static double Hue(Color c) { var d = System.Drawing.Color.FromArgb(c.R, c.G, c.B); return d.GetHue(); }
            static bool Rule(Color c, Color a) => (Hue(c) - Hue(a) + 360) % 360 is > 120 and < 240;
            for (int i = 0; i < 4000; i++)
            {
                Color Any() => Color.FromRgb((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
                Color acc = Any(), acc2 = Any(), pick = Any();
                if (Helpers.ChartColors.Grey(acc)) continue;
                bool light = i % 4 == 0;
                var bg = Col(ThemePresets.Find(light ? "Paper" : "Midnight")!.Background);
                foreach (var c in Helpers.ChartColors.FocalIdeas(acc, acc2, bg, light).Append(Helpers.ChartColors.Focal(null, acc, acc2, bg, light)).Append(Helpers.ChartColors.Focal(pick, acc, acc2, bg, light)))
                {
                    if (!Rule(c, acc)) off++;
                    if (Helpers.DesignTokens.Contrast(c, bg) < 5.9) dim++;
                }
                if (!Helpers.ChartColors.Grey(pick) && Rule(pick, acc) && Helpers.ChartColors.FocalAllowed(pick, acc, acc2) && Helpers.DesignTokens.Contrast(pick, bg) >= 6 && Helpers.ChartColors.Focal(pick, acc, acc2, bg, light) != pick) moved++;
            }
            foreach (var p in ThemePresets.All)
            {
                var ideas = Helpers.ChartColors.FocalIdeas(Col(p.Accent), Col(p.Accent2), Col(p.Background), p.Name is "Paper" or "Daylight");
                if (ideas.Count < 4) few++;
                Log($"{p.Name}: focal colours {string.Join(" ", ideas.Select(c => Helpers.ChartColors.HueName(c) + ThemeService.ToHex(c)))}");
            }
            Check(off == 0 && dim == 0 && moved == 0 && few == 0, $"focal colours: {off} outside the rule, {dim} hard to read, {moved} good picks changed, {few} themes with under four ideas");
            Check(new ThemeSettings { Accent3 = "#123456" }.Clone() is var kept && new ThemeSettings() is var to && Copied(to, kept) == "#123456", "a saved theme keeps its focal colour");
            static string? Copied(ThemeSettings to, ThemeSettings from) { to.CopyColorsFrom(from); return to.Accent3; }
            // Fonts: every one must load from the exe under the name the settings use, at both weights.
            foreach (var f in Helpers.HubFonts.All)
            {
                bool Own(FontWeight w) => new Typeface(Helpers.HubFonts.Family(f.Name, "Segoe UI"), FontStyles.Normal, w, FontStretches.Normal).TryGetGlyphTypeface(out var g)
                    && g.FontUri.ToString().Contains(f.File, StringComparison.OrdinalIgnoreCase) && (f.Bold == 0 || f.File == "IBMPlexMono" /* its semibold file names itself a separate family, so WPF thickens the regular */ || g.FontUri.ToString().Contains(w == FontWeights.SemiBold ? $"-{f.Bold}" : $"-{f.Regular}"));
                Check(Own(FontWeights.Normal) && Own(FontWeights.SemiBold) && f.Files().All(x => Helpers.HubFonts.Open(x.File) != null), "font " + f.Name);
            }
            Check(Helpers.HubFonts.Open("../Orpheus.ico") == null, "only fonts are served as fonts");
            Check(Helpers.HubFonts.Pairings.All(p => new[] { p.Heading, p.Text, p.Numbers }.All(n => Helpers.HubFonts.Find(n) != null || n.StartsWith("Segoe") || n.StartsWith("Cascadia"))), "font sets only use fonts that exist");
            ThemeService.Apply(ConfigService.Current.Theme);
            TuyaTest.Run(Log);
            var sealedKey = Widgets.LightsWidget.Protect("0123456789abcdef");
            Log($"Lights key storage: {(Widgets.LightsWidget.Unprotect(sealedKey) == "0123456789abcdef" && !sealedKey.Contains("0123") ? "pass" : "FAIL")}");
            var linkDir = Path.Combine(dir, "link");
            Task.Run(() => LinkTest.RunAsync(linkDir)).GetAwaiter().GetResult();
            foreach (var line in File.ReadAllLines(Path.Combine(linkDir, "linktest.txt"))) Log("Link " + line);
            Log("OK");
        }
        catch (Exception ex) { Log("FAILED: " + ex); }

        File.WriteAllText(Path.Combine(dir, "selftest.txt"), sb.ToString());
    }

    internal static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var x in FindAll<T>(c)) yield return x;
        }
    }

    public static async void Capture(MainWindow w, string dir)
    {
        Directory.CreateDirectory(dir);
        // ORPHEUS_TEST_THEME=Ice (any preset name): capture in that scheme.
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_THEME") is { Length: > 0 } scheme && ThemePresets.Find(scheme) is { } preset)
        {
            ConfigService.Current.Theme.CopyColorsFrom(preset);
            ThemeService.Apply(ConfigService.Current.Theme);
        }
        var fonts = new System.Text.StringBuilder();
        foreach (var name in new[] { ThemePresets.DefaultFont, ThemePresets.MonoFont })
        {
            var tf = new Typeface(new FontFamily(name), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            fonts.AppendLine($"{name}: {(tf.TryGetGlyphTypeface(out var g) ? g.FontUri.ToString() : "not found")}");
        }
        File.WriteAllText(Path.Combine(dir, "fonts.txt"), fonts.ToString());
        await Task.Delay(2500);
        foreach (var page in new[] { "Apps", "Settings" })
        {
            w.Navigate(page);
            await Task.Delay(900);
            Render(w, Path.Combine(dir, page + ".png"));
        }
        w.SetSidebar(true);
        await Task.Delay(500);
        Render(w, Path.Combine(dir, "Sidebar-icons.png"));
        w.SetSidebar(false);
        await Task.Delay(300);

        // "1" = panels and their menus, "looks" = every theme and font set, "sessions" = the Sessions tab and projects, "voice" = speaking, dictation and answers, "train" = voice training.
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_DASH") is { Length: > 0 } part)
        {
            if (part == "layouts") await LayoutTest.Run(w, dir); else if (part == "focal") await FocalTest(w, dir); else if (part == "voice") await VoiceTest(w, dir); else if (part == "sessions") await SessionsTest(w, dir); else if (part == "train") { w.Navigate("Dashboard"); await Task.Delay(6000); await TrainTest.Run(w, FindAll<Views.Pages.DashView>(w).First(), dir); } else if (part == "tools") await AgentTest.Tools(w, dir); else if (part == "agent") await AgentTest.Agent(w, dir); else await DashTest(w, dir, looks: part == "looks");
            Application.Current.Shutdown();
            return;
        }
        // The Dashboard and Today are web pages, so they need a screen capture, and time to fetch and draw.
        foreach (var page in new[] { "Dashboard", "Today" })
        {
            w.Navigate(page);
            await Task.Delay(9000);
            CaptureScreen(w, Path.Combine(dir, page + ".png"));
        }

        await CaptureLocalAi(w, dir);
        await CaptureLink(w, dir);

        // Claude page chrome (header pickers, composer buttons) without starting Claude Code: the view is built
        // but never activated, so no browser or session starts. The model menu is opened to check it too.
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_CLAUDE") == "1")
        {
            var cv = new Views.Pages.ClaudeView();
            var host = new System.Windows.Controls.Border { Child = cv, Width = 1100, Height = 640 };
            host.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "WindowBrush");
            host.Measure(new Size(1100, 640));
            host.Arrange(new Rect(0, 0, 1100, 640));
            host.UpdateLayout();
            var rtb = new RenderTargetBitmap(1100, 640, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);
            SavePng(rtb, Path.Combine(dir, "Claude.png"));
            var send = FindAll<System.Windows.Controls.Button>(cv).First(b => (b.ToolTip as string)?.StartsWith("Send") == true);
            var glyph = FindAll<System.Windows.Controls.TextBlock>(send).First();
            var at = glyph.TranslatePoint(new Point(0, 0), send);
            File.WriteAllText(Path.Combine(dir, "claude.txt"),
                $"send {send.ActualWidth}x{send.ActualHeight}; arrow {glyph.ActualWidth:F1}x{glyph.ActualHeight:F1} at {at.X:F1},{at.Y:F1}\n" +
                $"chat model: {Claude.ClaudeModels.Chat}; finigan: {Claude.ClaudeModels.ForModule("finigan")}; chat for finigan: {Claude.ClaudeModels.ChatFor("finigan")}; for momentum: {Claude.ClaudeModels.ChatFor("momentum")}\n");
            w.Navigate("Settings");
            await Task.Delay(700);
            if (FindAll<Views.Pages.SettingsView>(w).FirstOrDefault()?.FindName("ModuleModelsList") is FrameworkElement list)
            {
                list.BringIntoView(new Rect(0, 0, 10, list.ActualHeight + 120));
                await Task.Delay(500);
                Render(w, Path.Combine(dir, "Settings-claude.png"));
            }
        }

        // Health, notifications, usage and backup settings; the low-memory banner (with made-up numbers).
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_FEATURES") == "1")
        {
            Services.NotificationCenter.Post("Test alert", "A notification posted by the capture test.", popup: false);
            w.ShowMemoryBannerForTest(new Services.MemoryWatch.Report(900, 16057,
                new List<(string, long)> { ("VS Code", 3400), ("Edge", 1900), ("Teams", 800) },
                Modules.ModuleManager.All.Take(2).Select(h => (h, 250L)).ToList()));
            w.Navigate("Settings");
            await Task.Delay(1500);
            var sv = FindAll<Views.Pages.SettingsView>(w).FirstOrDefault();
            foreach (var name in new[] { "HealthList", "PopupsBox", "UsageGrid", "BackupStatus" })
            {
                if (sv?.FindName(name) is not FrameworkElement el) continue;
                el.BringIntoView(new Rect(0, -260, 10, el.ActualHeight + 300));
                await Task.Delay(name == "UsageGrid" ? 4000 : 600);
                Render(w, Path.Combine(dir, $"Feature-{name}.png"));
            }
            if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_BACKUP") is { Length: > 0 } backupDir)
            {
                ConfigService.Current.Backup.Folder = backupDir;
                ConfigService.Current.Backup.Keep = 2;
                var paths = new List<string?>();
                for (int i = 0; i < 3; i++) { paths.Add(await Services.BackupService.RunAsync()); await Task.Delay(1100); }
                var zips = Directory.GetFiles(backupDir, "*.zip");
                using var z = System.IO.Compression.ZipFile.OpenRead(paths.Last()!);
                File.WriteAllText(Path.Combine(dir, "backup.txt"),
                    $"error: {ConfigService.Current.Backup.LastError}\nzips kept: {zips.Length}\nentries: {z.Entries.Count}\n" +
                    string.Join("\n", z.Entries.Select(e => e.FullName).GroupBy(n => string.Join('/', n.Split('/').Take(3))).Select(g => $"{g.Key} ({g.Count()})")) +
                    $"\nconfig readable: {Services.BackupService.ReadConfigFromZip(paths.Last()!).Length > 0}");
            }
            var usage = await Task.Run(Claude.ClaudeUsage.Read);
            File.WriteAllLines(Path.Combine(dir, "usage.txt"), usage.Select(r =>
                $"{r.Source}: 5h {r.FiveHours.AllTokens} ({r.FiveHours.Calls}) · today {r.Today.AllTokens} ({r.Today.Calls}) · week {r.Week.AllTokens} ({r.Week.Calls}) · {r.Note}"));
        }

        // Custom title bar: Windows must see our maximise button as one (for Snap layouts), and the
        // strip beside it as a draggable caption. Also a real screen grab, since the frame isn't in the visual tree.
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_CHROME") == "1")
        {
            w.Navigate("Settings");
            await Task.Delay(500);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            int Hit(Point screen) => (int)SendMessage(hwnd, 0x0084, IntPtr.Zero, (IntPtr)(((int)screen.Y << 16) | ((int)screen.X & 0xFFFF)));
            var max = w.MaxButton.PointToScreen(new Point(w.MaxButton.ActualWidth / 2, w.MaxButton.ActualHeight / 2));
            var strip = w.MaxButton.PointToScreen(new Point(-300, 16));
            var page = w.MaxButton.PointToScreen(new Point(-300, 120));
            File.WriteAllText(Path.Combine(dir, "chrome.txt"),
                $"max button: {Hit(max)} (want 9)\ncaption strip: {Hit(strip)} (want 2)\npage: {Hit(page)} (want 1)\n" +
                $"window rect: {WinSize(hwnd)}  content: {w.Root.ActualWidth * VisualTreeHelper.GetDpi(w).DpiScaleX:0}x{w.Root.ActualHeight * VisualTreeHelper.GetDpi(w).DpiScaleY:0}  window: {w.ActualWidth}x{w.ActualHeight} dpi {VisualTreeHelper.GetDpi(w).DpiScaleX}\n");
            // The actual pixels on screen (PrintWindow can leave junk where a borderless window used to have a frame).
            w.Topmost = true; w.Activate();
            await Task.Delay(400);
            GetWindowRect(hwnd, out var wr);
            var sdc = GetDC(IntPtr.Zero);
            var mdc = CreateCompatibleDC(sdc);
            var sbmp = CreateCompatibleBitmap(sdc, wr.Right - wr.Left, wr.Bottom - wr.Top);
            var prev = SelectObject(mdc, sbmp);
            BitBlt(mdc, 0, 0, wr.Right - wr.Left, wr.Bottom - wr.Top, sdc, wr.Left, wr.Top, 0x00CC0020);
            SelectObject(mdc, prev);
            SavePng(System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(sbmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()), Path.Combine(dir, "Chrome-screen.png"));
            DeleteObject(sbmp); DeleteDC(mdc); ReleaseDC(IntPtr.Zero, sdc);
            w.Topmost = false;
        }

        // Animated background, with and without a (simulated) mouse passing through it.
        // Every animated background: the layer alone with a simulated mouse, plus timing of its frame work.
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_BG") == "1" && FindAll<Controls.AnimatedBackground>(w).FirstOrDefault() is { } bg)
        {
            var theme = ConfigService.Current.Theme;
            var before = theme.BackgroundEffect;
            var report = new System.Text.StringBuilder();
            w.Navigate("Settings");
            foreach (var (key, _, _) in Controls.Backgrounds.BackgroundEffects.All)
            {
                theme.BackgroundEffect = key;
                ThemeService.Apply(theme);
                // Sweep the simulated mouse across, so interactions (ripples, trails, parting) show up.
                for (int step = 0; step < 22; step++)
                {
                    bg.TestMouse = new Point(bg.ActualWidth * (0.35 + step * 0.012), bg.ActualHeight * (0.45 - step * 0.004));
                    await Task.Delay(100);
                }
                RenderElement(bg, Path.Combine(dir, $"Bg-{key}.png"));
                if (bg.CurrentEffect is { } fx)
                {
                    var step = new System.Diagnostics.Stopwatch(); var draw = new System.Diagnostics.Stopwatch();
                    for (int i = 0; i < 60; i++)
                    {
                        step.Start(); fx.Advance(1 / 40.0, 100 + i / 40.0, bg.TestMouse); step.Stop();
                        draw.Start();
                        var dv = new DrawingVisual();
                        using (var dc = dv.RenderOpen()) fx.Render(dc, 0.6);
                        draw.Stop();
                    }
                    report.AppendLine($"{key,-14} step {step.Elapsed.TotalMilliseconds / 60:0.00} ms, draw {draw.Elapsed.TotalMilliseconds / 60:0.00} ms at {bg.ActualWidth:0}x{bg.ActualHeight:0}");
                    // The same effect on a full-width ultrawide.
                    var big = Controls.Backgrounds.BackgroundEffects.All.First(e => e.Key == key).Create();
                    big.SetPalette(new Controls.Backgrounds.Palette(Colors.OrangeRed, Colors.White, Color.FromRgb(20, 20, 24), Colors.HotPink));
                    big.Resize(3440, 1390);
                    big.Advance(0.02, 1, null);
                    step.Reset(); draw.Reset();
                    for (int i = 0; i < 60; i++)
                    {
                        step.Start(); big.Advance(1 / 40.0, 100 + i / 40.0, new Point(1700, 600)); step.Stop();
                        draw.Start();
                        var dv = new DrawingVisual();
                        using (var dc = dv.RenderOpen()) big.Render(dc, 0.6);
                        draw.Stop();
                    }
                    report.AppendLine($"{"",-14} step {step.Elapsed.TotalMilliseconds / 60:0.00} ms, draw {draw.Elapsed.TotalMilliseconds / 60:0.00} ms at 3440x1390 (fps {big.Fps})");
                }
            }
            bg.TestMouse = null;
            theme.BackgroundEffect = before;
            ThemeService.Apply(theme);
            File.WriteAllText(Path.Combine(dir, "bg-timing.txt"), report.ToString());
        }

        var original = ConfigService.Current.Theme.Clone();
        ConfigService.Current.Theme.CopyColorsFrom(ThemePresets.Find("Paper")!);
        ThemeService.Apply(ConfigService.Current.Theme);
        w.Navigate("Settings");
        await Task.Delay(900);
        Render(w, Path.Combine(dir, "Settings-light.png"));
        ConfigService.Current.Theme = original;
        ThemeService.Apply(original);

        var edit = new Views.Dialogs.AppEditDialog(null) { Owner = w };
        edit.Show();
        await Task.Delay(900);
        Render(edit, Path.Combine(dir, "AppEdit.png"));
        edit.Close();

        var import = new Views.Dialogs.ImportDialog { Owner = w };
        import.Show();
        await Task.Delay(4000);
        Render(import, Path.Combine(dir, "Import.png"));
        import.Close();

        // A real hub module, captured from the screen because WebView2 content isn't in WPF's visual tree.
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_MODULE") is { Length: > 0 } moduleFolder)
        {
            var m = Modules.ModuleManifest.Load(moduleFolder);
            if (!ConfigService.Current.Modules.Any(e => e.Id == m.Id))
                ConfigService.Current.Modules.Add(new ModuleEntry { Id = m.Id, Name = m.Name, Icon = m.Icon, Folder = m.ModuleFolder, ApprovedHash = m.Hash });
            Modules.ModuleManager.Reload();
            w.Activate();
            w.Navigate("module:" + m.Id);
            var host = Modules.ModuleManager.Find(m.Id)!;
            for (int i = 0; i < 120 && host.State is Modules.ModuleState.Starting or Modules.ModuleState.Stopped; i++) await Task.Delay(500);
            await Task.Delay(8000); // let the page load its data
            CaptureScreen(w, Path.Combine(dir, "Module.png"));
            w.Navigate("Settings");
            await Task.Delay(800);
            if (FindAll<Views.Pages.SettingsView>(w).FirstOrDefault()?.FindName("ModulesList") is FrameworkElement modules)
            {
                modules.BringIntoView(new Rect(0, -60, 10, modules.ActualHeight + 120));
                await Task.Delay(500);
            }
            CaptureScreen(w, Path.Combine(dir, "Settings-modules.png"));
            Modules.ModuleManager.StopAll();
        }

        // The Notes page with a scratch notes folder (never the real one).
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_NOTES") is { Length: > 0 } notesFolder)
        {
            ConfigService.Current.Notes.Folder = notesFolder;
            ConfigService.Current.Notes.ObsidianVault = "";
            Services.Notes.NotesStore.Restart();
            var log = new System.Text.StringBuilder();
            try
            {
                Services.Notes.NotesStore.Create("Kyoto trip", "Trips",
                    "## Plan\n\n- [x] Book flights\n- [ ] Ryokan in Gion\n\n| Day | Where |\n|---|---|\n| 1 | Fushimi Inari |\n| 2 | Arashiyama |\n",
                    ["travel", "japan"], "you");
                log.AppendLine(Services.Notes.NotesInbox.Apply(
                    """{"action":"append","topic":"Job interviews","title":"Mock interview: system design","markdown":"- Asked about **caching**\n- Follow up on queues","tags":["interview"]}""",
                    "claude"));
                log.AppendLine(Services.Notes.NotesInbox.Apply(
                    """{"action":"append","topic":"Job interviews","markdown":"Second entry with `code`.","tags":["interview","followup"]}""",
                    "claude"));
                log.AppendLine(Services.Notes.NotesInbox.Apply("""{"action":"append","markdown":"Loose thought for the inbox."}""", "claude"));
                foreach (var n in Services.Notes.NotesStore.List()) log.AppendLine($"{n.Path} | {n.Title} | {string.Join(",", n.Tags)}");
                log.AppendLine("---- Topics/Job interviews.md");
                log.AppendLine(File.ReadAllText(Path.Combine(notesFolder, "Topics", "Job interviews.md")));
            }
            catch (Exception ex) { log.AppendLine("FAILED: " + ex); }
            File.WriteAllText(Path.Combine(dir, "notes.txt"), log.ToString());
            w.Activate();
            w.Navigate("notes:Topics/Job interviews.md");
            await Task.Delay(9000);
            CaptureScreen(w, Path.Combine(dir, "Notes.png"));
            w.Navigate("notes:Trips/Kyoto trip.md");
            await Task.Delay(2500);
            if (FindAll<Views.Pages.NotesView>(w).FirstOrDefault() is { } nv)
            {
                await nv.TestTypeAsync("Typed by the capture test.");
                await Task.Delay(2500); // autosave waits 700 ms after the last key
                var saved = File.ReadAllText(Path.Combine(notesFolder, "Trips", "Kyoto trip.md"));
                File.AppendAllText(Path.Combine(dir, "notes.txt"), "---- saved after typing: " + saved.Contains("Typed by the capture test.") + "\n" + saved);
            }
            CaptureScreen(w, Path.Combine(dir, "Notes-trip.png"));
            w.Navigate("Settings");
            await Task.Delay(800);
            if (FindAll<Views.Pages.SettingsView>(w).FirstOrDefault()?.FindName("NotesFolderText") is FrameworkElement nf)
            {
                nf.BringIntoView(new Rect(0, -80, 10, 400));
                await Task.Delay(500);
            }
            CaptureScreen(w, Path.Combine(dir, "Settings-notes.png"));
        }

        Application.Current.Shutdown();
    }

    /// <summary>
    /// The Local AI page: as it is with Ollama out of reach (capture never contacts it), then with sample models
    /// and a sample chat at the normal and the short window size, with an uncensored model active, the model
    /// menu's rows, and its Settings section. Night Shift is pretended to be installed (never run) so its buttons show.
    /// </summary>
    /// <summary>ORPHEUS_TEST_DASH=1: clicks through the Dashboard and Today in the real window and checks what was saved.</summary>
    static async Task DashTest(MainWindow w, string dir, bool looks)
    {
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add($"{(ok ? "pass" : "FAIL")}  {what}");
        try
        {
            w.Navigate("Dashboard");
            await Task.Delay(9000);
            var v = FindAll<Views.Pages.DashView>(w).First();
            var set = ConfigService.Current.Dash;
            Check(v.TestReady, "the page loaded and said hello");
            await v.TestScript("window.__errs=[];addEventListener('error',e=>__errs.push(e.message));{const c=console.error;console.error=(...a)=>{__errs.push(a.join(' '));c(...a)}};draw()");
            log.Add("panels: " + await v.TestScript("[...document.querySelectorAll('#dashboard .card')].filter(c=>!c.hidden).map(c=>c.dataset.id+(c.querySelector('[data-c] svg')?'*':'')).join(' ')") + "  (* has a graph)");
            log.Add("fonts: " + await v.TestScript("[...document.fonts].filter(f=>f.status==='loaded').map(f=>f.family+' '+f.weight).join(', ')"));
            if (looks) { await LooksTest(w, dir, v, log, Check); return; }
            CaptureScreen(w, Path.Combine(dir, "Dashboard.png"));

            const string click = "((q,t)=>{const b=[...document.querySelectorAll(q)].find(b=>!t||b.textContent.trim()===t);b&&b.click();return !!b})";
            Check(await v.TestScript(click + "('.w-market button','1Y')") == "true" || await v.TestScript(click + "('.card button','1Y')") == "true", "found a period button");
            await Task.Delay(2500);
            Check(DashPanels.MarketPeriod("market") == "1Y" || DashPanels.FxPeriod("fx") == "1Y", "the period picked is saved");
            await v.TestScript("$('newtodo').value='Test <b>item</b>';$('newtodo').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}))");
            await Task.Delay(700);
            Check((await v.TestScript("document.querySelector('.w-todo').textContent")).Contains("Test"), "a to-do can be added");
            Check(await v.TestScript("document.querySelectorAll('.w-todo .td b').length") == "0", "to-do text is not treated as HTML");
            await v.TestScript("document.querySelector('.w-todo .td input').click()");
            await Task.Delay(700);
            Check(await v.TestScript("document.querySelector('.w-todo .td input').checked") == "true", "a to-do can be ticked");
            // Figures round the Swarm, and This PC at each size, with an hour of made-up readings.
            await v.TestScript("(()=>{const n=Date.now()/1000;src.nightstate={data:{usage:{at:n-600,five_hour:.08,five_hour_resets_at:n+9000,seven_day:.56,seven_day_resets_at:n+260000}}};src.pc={data:Array.from({length:60},(_,i)=>[n-3570+i*60,Math.max(2,Math.round(28+18*Math.sin(i/5)+14*Math.sin(i*1.7))),Math.round(52+6*Math.sin(i/14)),63])};draw()})()");
            foreach (var (name, size, tall, by) in new[] { ("small", "s", "0", "cpu"), ("normal", "", "", "cpu"), ("tall", "m", "1", "mem"), ("wide", "f", "0", "cpu") })
            {
                await v.TestScript($"opt('pc','size','{size}');opt('pc','tall','{tall}');opt('pc','by','{by}')");
                await Task.Delay(800);
                await v.TestScript("$('toast')?.remove();cards.pc.scrollIntoView({block:'center'})");
                await Task.Delay(400);
                await v.TestPicture(Path.Combine(dir, $"Pc-{name}.png"));
                Check(await v.TestScript("(()=>{const r=[...cards.pc.querySelectorAll('.pr')].filter(x=>x.offsetHeight),b=cards.pc.querySelector('.body');return r.length>1&&b.scrollHeight<=b.clientHeight+1})()") == "true", $"This PC, {name}: programs listed and nothing cut off: " + await v.TestScript("(()=>{const b=cards.pc.querySelector('.body'),c=b.querySelector('.c');return `${b.clientWidth}x${b.clientHeight}, chart ${c?.clientHeight}, needs ${b.scrollHeight}`})()"));
            }
            await v.TestScript("opt('pc','size','');opt('pc','tall','');opt('pc','by','');scrollTo(0,0)");
            await Task.Delay(500);
            Check(await v.TestScript("document.querySelector('.focus .use').innerText.replace(/\\s+/g,' ')") is var used && used.Contains("56%") && used.Contains("8%"), "the Needs you card shows how much of the plan is used: " + used);
            Check(await v.TestScript("!document.querySelector('.hero .fu, .hero .bl')&&(()=>{const b=cards.focus.querySelector('.body'),c=cards.focus.getBoundingClientRect(),u=cards.focus.querySelector('.use').getBoundingClientRect();return b.scrollHeight<=b.clientHeight+1&&u.bottom<=c.bottom&&u.top>c.top})()") == "true", "and not on the Swarm, with nothing cut off");
            await v.TestPicture(Path.Combine(dir, "Figures.png"));
            await v.TestScript("setHero('classic:left')");
            await Task.Delay(900);
            await v.TestPicture(Path.Combine(dir, "Figures-classic.png"));
            await v.TestScript("resetPanels()");
            await Task.Delay(700);
            await v.TestScript("arranging(true)");
            await Task.Delay(400);
            CaptureScreen(w, Path.Combine(dir, "Dashboard-arrange.png"));
            await v.TestScript("document.querySelector('[data-hide=net]').click()");
            await Task.Delay(700);
            await ArrangeTest(dir, v, Check);
            Check(set.Hidden.Contains("net") && set.Order.Count > 0, $"arranging is saved (hidden {string.Join(",", set.Hidden)})");
            await v.TestScript(click + "('#tray button','Put everything back')");
            await v.TestScript(click + "('#tools button','Done')");
            await Task.Delay(700);
            Check(set.Hidden.Count == 0, "everything can be put back");
            await HeroTest(w, dir, v, Check);

            // Notifications: a dot by Today until you've looked, then the list on Today itself.
            Services.NotificationCenter.Post("Backup <b>failed</b>", "The folder couldn't be reached.", popup: false);
            await Task.Delay(300);
            Check(w.TodayDotForTest, "a new notification puts a dot by Today");
            w.Navigate("Today");
            await Task.Delay(3000);
            Check(!w.TodayDotForTest && await v.TestScript("document.querySelector('.w-feed .nf.new1 b')?.textContent") == "\"Backup \\u003Cb>failed\\u003C/b>\"", "Today lists it as plain text, and the dot goes");
            Check(await v.TestScript("document.querySelectorAll('.wire path').length === document.querySelectorAll('.w-core .sat').length") == "true", "every module by the Swarm has its track");
            CaptureScreen(w, Path.Combine(dir, "Today.png"));
            Check(await v.TestScript("!$('today').hidden && $('dashboard').hidden") == "true", "Today shows in the same page");
            w.Navigate("Dashboard");
            await Task.Delay(1200);
            Check(Services.NotificationCenter.Unread == 0 && !w.TodayDotForTest, "leaving Today marks them read");
            await v.TestScript("send({t:'clearnotes'})");
            await Task.Delay(400);
            Check(Services.NotificationCenter.Items.Count == 0 && await v.TestScript("loc.notes.length") == "0", "and they can be cleared");

            // Right-click menus, the gallery and every kind of panel.
            await v.TestClick(".w-market .head h2, .w-market .head select", "right");
            await Task.Delay(400);
            Check(await v.TestScript("!!$('menu')&&$('menu').textContent.includes('Find another')") == "true", "right-clicking Markets opens its options");
            await v.TestPicture(Path.Combine(dir, "Menu-market.png"));
            await v.TestScript("[...$('menu').querySelectorAll('.mi')].find(b=>b.textContent==='Gold').click()");
            await Task.Delay(2500);
            Check(DashPanels.Symbol("market") == "GC=F" && await v.TestScript("!!cards.market.querySelector('[data-c] svg')") == "true", "the market can be changed, and its graph is fetched");
            var all = await v.TestScript("Object.keys(P).filter(t=>MANY.has(t)||P[t].off).map(t=>{const p=P[t];if(p.mod&&!mod(p.mod))return t+':needs module';const id=addPanel(t);return t+':'+(id||'already there')}).join(' ')");
            log.Add("added: " + all);
            await Task.Delay(1500);
            // A real town (London), so the outdoor panels fetch and draw.
            (set.Weather["lat"], set.Weather["lon"], set.Weather["place"]) = ("51.51", "-0.13", "London, GB");
            v.Reload();
            await v.TestScript("opt('fx','conv','1');opt('countdown','title','Trip');opt('countdown','date','2027-02-01');opt('clock','secs','1');opt('market','size','l');opt('market','label','My gold');");
            await Task.Delay(5000);
            log.Add("panels now: " + await v.TestScript("visible().map(i=>i+(cards[i].querySelector('.none')?'('+cards[i].querySelector('.none').textContent.slice(0,40)+')':'')).join(', ')"));
            int extra = set.Panels.Count(p => !DashPanels.Types.Contains(p.Id));
            Check(extra >= 4, $"second copies are saved ({extra})");
            Check(set.Order.Count > 25 && set.Panels.All(p => set.Order.Contains(p.Id)), "and have their place in the order");
            Check(await v.TestScript("cards.market.querySelector('h2')?.textContent") == "\"My gold\"", "a panel can be renamed");
            Check(await v.TestScript("/\\d:\\d\\d:\\d\\d/.test(cards.clock.textContent)") == "true", "the clock shows seconds when asked");
            await v.TestScript("{const t=cards.notes.querySelector('textarea');t.focus();t.value='Kept <b>';t.dispatchEvent(new Event('input',{bubbles:true}))}");
            await Task.Delay(1000);
            Check(DashPanels.Store("notes").Settings.GetValueOrDefault("text") == "Kept <b>", "a note is saved");
            var second = set.Panels.First(p => p.Type == "market" && p.Id != "market").Id;
            await v.TestScript($"opt('{second}','symbol','BTC-USD');opt('{second}','symbol','not a symbol!');opt('{second}','nonsense','1');opt('nothere','size','l')");
            await Task.Delay(600);
            var kept = set.Panels.First(p => p.Id == second).Settings;
            Check(kept.GetValueOrDefault("symbol") == "BTC-USD" && !kept.ContainsKey("nonsense") && set.Panels.All(p => p.Id != "nothere"), "only allowed options are kept");
            await v.TestScript($"removePanel('{second}')");
            await Task.Delay(500);
            bool gone = set.Panels.All(p => p.Id != second);
            await v.TestScript("document.querySelector('#toast button').click()");
            await Task.Delay(700);
            Check(gone && set.Panels.FirstOrDefault(p => p.Id == second)?.Settings.GetValueOrDefault("symbol") == "BTC-USD", "removing a panel can be undone, options and all");
            Check((await v.TestScript("JSON.stringify(loc)")).Contains("lights") && !(await v.TestScript("JSON.stringify(loc.lights||{})")).Contains("key", StringComparison.OrdinalIgnoreCase), "no light keys reach the page");
            var found = await DashData.FindSymbols("vanguard s&p 500");
            Check(found is { Count: > 0 }, $"markets can be found by name ({found?.Count})");
            Check(await v.TestScript("['weather','sun','air'].every(i=>cards[i].querySelector('[data-c] svg'))") == "true", "weather, daylight and air draw for a real town: " + await v.TestScript("['sun','air'].map(i=>cards[i].querySelector('.body').innerText.replace(/\\s+/g,' ')).join(' / ')"));
            for (int i = 0; i < 5; i++)
            {
                await v.TestScript($"scrollTo(0,{i * 850})");
                await Task.Delay(350);
                await v.TestPicture(Path.Combine(dir, $"All-{i}.png"));
            }
            log.Add("cut-off labels: " + await v.TestScript(CutOff));
            await v.TestScript("scrollTo(0,0);gallery()");
            await Task.Delay(500);
            await v.TestPicture(Path.Combine(dir, "Gallery.png"));
            await v.TestScript("document.querySelector('dialog').close()");
            await v.TestClick("#tools");
            w.Navigate("Settings");
            await Task.Delay(1200);
            Render(w, Path.Combine(dir, "Settings.png"));
            log.Add("page errors: " + await v.TestScript("__errs.join(' | ')"));
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        finally { File.WriteAllLines(Path.Combine(dir, "dash.txt"), log); }
    }

    /// <summary>Moving and resizing, the Swarm included, with real mouse and keys; then undoing it all.</summary>
    static async Task ArrangeTest(string dir, Views.Pages.DashView v, Action<bool, string> Check)
    {
        var set = ConfigService.Current.Dash;
        async Task<string> Now(string id) => await v.TestScript($"JSON.stringify(now1['{id}'])");
        string tier = (await v.TestScript("st.tier")).Trim('"');
        async Task<bool> Tidy() => await v.TestScript("(()=>{const v=Object.entries(now1);return v.length===visible().length&&v.every(([a,r])=>r[0]>=0&&r[1]>=0&&r[0]+r[2]<=COLS[st.tier]&&v.every(([b,q])=>a===b||!hit(r,q)))})()") == "true";
        string first = await v.TestScript("JSON.stringify(sorted(now1))"), hero = await Now("hero"), focus = await Now("focus");
        Check(await Tidy(), $"the first arrangement has every panel and no overlaps ({tier}): {first}");
        await v.TestDrag(".w-hero .arr", .5, .3, -500, 0, Path.Combine(dir, "Arrange-drag.png"));
        string moved = await Now("hero");
        Check(moved != hero && moved.StartsWith("\"[0,") && await Tidy(), $"the Swarm can be dragged to the other side: {hero} to {moved}, and the headline went {focus} to {await Now("focus")}");
        await Task.Delay(300);
        Check(set.Spots.TryGetValue(tier, out var kept) && kept.TryGetValue("hero", out var h) && $"\"[{string.Join(",", h)}]\"" == moved, "and Orpheus keeps where it is");
        double was = double.Parse(await v.TestScript("cards.hero.querySelector('canvas').clientWidth"));
        await v.TestDrag(".w-hero .grip", .5, .5, -190, -110, Path.Combine(dir, "Arrange-resize.png"));
        Check(await Now("hero") != moved && double.Parse(await v.TestScript("cards.hero.querySelector('canvas').clientWidth")) < was && await Tidy(), $"and made smaller by its corner, animation and all: {await Now("hero")}");
        string before = await Now("weather");
        await v.TestScript("cards.weather.querySelector('.arr').focus();for(const [key,shiftKey] of [['ArrowLeft',false],['ArrowDown',true]])cards.weather.querySelector('.arr').dispatchEvent(new KeyboardEvent('keydown',{key,shiftKey,bubbles:true}))");
        await Task.Delay(300);
        Check(await Now("weather") != before && await Tidy(), $"arrow keys move and resize too: {before} to {await Now("weather")}");
        await v.TestScript("while(past.length)unmove()");
        await Task.Delay(400);
        Check(await v.TestScript("JSON.stringify(sorted(now1))") == first, "Undo goes all the way back: " + await Now("hero"));
        await v.TestScript("st.arrange||arranging(true)");
        Check(await v.TestScript("(()=>{let bad=0;const r=seeded(9);for(let i=0;i<400;i++){const ids=Object.keys(now1),id=ids[r()*ids.length|0],c=COLS[st.tier],n=r()<.6?shift(now1,id,r()*c|0,r()*30|0,c):stretch(now1,id,1+r()*c|0,1+r()*14|0,c),v=Object.entries(n);if(v.length!==ids.length||v.some(([a,p])=>p[0]<0||p[1]<0||p[0]+p[2]>c||v.some(([b,q])=>a!==b&&hit(p,q))))bad++;now1=n}layout();return bad})()") == "0", "400 random moves and resizes never overlap or lose a panel");
    }

    /// <summary>Every way of showing the Swarm, picked as Settings does, on an untouched dashboard and on a rearranged one.</summary>
    static async Task HeroTest(MainWindow w, string dir, Views.Pages.DashView v, Action<bool, string> Check)
    {
        var set = ConfigService.Current.Dash;
        const string tidy = "(()=>{const v=Object.entries(now1);return v.length===visible().length&&v.every(([a,r])=>r[0]>=0&&r[1]>=0&&r[0]+r[2]<=COLS[st.tier]&&v.every(([b,q])=>a===b||!hit(r,q)))})()";
        string tier = (await v.TestScript("st.tier")).Trim('"'), screen = tier == "x" ? "x" : "m", first = await v.TestScript("JSON.stringify(sorted(now1))");
        foreach (var (style, _, _) in DashPanels.HeroStyles)
            foreach (var (side, _) in DashPanels.HeroSides)
            {
                DashPanels.SetHero(screen, style, side);
                await Task.Delay(500);
                var want = DashPanels.Plan(tier, style, side);
                bool ok = await v.TestScript(tidy) == "true" && await v.TestScript("JSON.stringify(now1.hero)") == $"\"[{string.Join(",", want["hero"])}]\""
                    && await v.TestScript("!cards.focus.hidden") == (style == "classic" ? "false" : "true") && await v.TestScript("!!cards.hero.querySelector('.brief')") == (style == "classic" ? "true" : "false");
                Check(ok, $"Swarm: {style}, {side} ({tier}): {await v.TestScript("JSON.stringify(now1.hero)")}");
                if (side == "left") await v.TestPicture(Path.Combine(dir, $"Hero-{style}.png"));
            }
        await Task.Delay(300);
        Check(set.Hero.GetValueOrDefault(screen) == "classic:right" && set.Placed.GetValueOrDefault(tier) == "classic:right", "the choice is saved");
        DashPanels.SetHero(screen, "beside", "right");
        await Task.Delay(500);
        if (screen == "m") Check(await v.TestScript("JSON.stringify(sorted(now1))") == first, "and back again puts every panel where it started");

        // Rearranged by hand: the other panels keep their places as far as they can.
        await v.TestScript("keep(shift(now1,'night',0,30,COLS[st.tier]))");
        await v.TestScript("setHero('beside:left')");
        await Task.Delay(500);
        Check(await v.TestScript(tidy) == "true" && await v.TestScript("now1.hero[0]===0") == "true", "on a rearranged dashboard the Swarm still moves and nothing overlaps");
        await v.TestScript("$('toast').querySelector('button').click()");
        await Task.Delay(500);
        Check(await v.TestScript("now1.hero[0]>0&&heroKey()==='beside:right'") == "true" && DashPanels.Hero(screen) == ("beside", "right"), "and Undo takes it back");
        await v.TestScript("nudge('hero',-1,0)");
        await Task.Delay(400);
        Check(DashPanels.Hero(screen).Side == "own", "moving the Swarm by hand is remembered as your own place");
        Check(await v.TestScript("(()=>{let bad=0;const r=seeded(4),T=st.tier;for(const t of ['m','x','s'])for(const key of Object.keys(PLANS[t]))for(let i=0;i<12;i++){let L=copy(PLANS[t][t==='x'?'under:centre':'beside:right']);for(let k=0;k<5;k++){const ids=Object.keys(L);L=shift(L,ids[r()*ids.length|0],r()*COLS[t]|0,r()*25|0,COLS[t])}const h=loc.setup.hero;loc.setup.hero={m:key,x:key};const n=around(t,L,Object.keys(L)),v=Object.entries(n);loc.setup.hero=h;if(v.length!==Object.keys(L).length||v.some(([a,p])=>p[0]<0||p[1]<0||p[0]+p[2]>COLS[t]||v.some(([b,q])=>a!==b&&hit(p,q))))bad++}return bad})()") == "0", "no overlaps from any arrangement, on any size of screen");
        w.Navigate("Settings");
        await Task.Delay(700);
        FindAll<System.Windows.Controls.TextBlock>(w).FirstOrDefault(t => t.Text == "General" && t.IsVisible)?.BringIntoView();
        await Task.Delay(700);
        Render(w, Path.Combine(dir, "Settings-hero.png"));
        w.Navigate("Dashboard");
        await Task.Delay(500);
        await v.TestScript("resetPanels();$('toast')?.remove()");
        await Task.Delay(600);
        Check(await v.TestScript("JSON.stringify(sorted(now1))") == first && set.Hero.Count == 0, "Put everything back also puts the Swarm back: " + string.Join(",", set.Hero) + " " + await v.TestScript("JSON.stringify(sorted(now1))"));
    }

    const string CutOff = "[...document.querySelectorAll('.card:not([hidden]) svg')].flatMap(s=>{const r=s.getBoundingClientRect();return [...s.querySelectorAll('text')].filter(t=>{const b=t.getBoundingClientRect();return b.left<r.left-2||b.right>r.right+2}).map(t=>s.closest('.card').dataset.id+':'+t.textContent)}).join(', ')";

    /// <summary>
    /// The voice, end to end: speak a sentence, dictate it back, then ask Claude in the page through a pretend microphone (run
    /// with WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS="--use-fake-device-for-media-stream --use-file-for-fake-audio-capture=... --mute-audio").
    /// </summary>
    static async Task VoiceTest(MainWindow w, string dir)
    {
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add($"{(ok ? "pass" : "FAIL")}  {what}");
        try
        {
            Check(Voice.VoiceEngine.Included && Voice.VoiceModels.Ready("say") && Voice.VoiceModels.Ready("hear"), "the engine and both models are here");
            Check(Voice.SpeechText.ForSpeaking("## Hi\n- **£5.50** and 50p, see [this](https://a.b/c) at 8°C") == "Hi 5 pounds 50 and 50 pence, see this at 8 degrees", "text is made speakable: " + Voice.SpeechText.ForSpeaking("## Hi\n- **£5.50** and 50p, see [this](https://a.b/c) at 8°C"));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            long first = 0;
            int rate = 0;
            var pcm = new List<byte>();
            var said = new TaskCompletionSource<string?>();
            Voice.VoiceEngine.Say("It is raining in London this evening. Remind me to check the merge in program dot c s.", c =>
            {
                if (c.Pcm != null) { if (first == 0) first = sw.ElapsedMilliseconds; rate = c.Rate; pcm.AddRange(Convert.FromBase64String(c.Pcm)); }
                if (c.Done) said.TrySetResult(c.Error);
            });
            var error = await said.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Check(error == null && pcm.Count > 48000, $"spoke: first sound {first} ms after a cold start, {pcm.Count / 2.0 / rate:F1} s of speech in {sw.ElapsedMilliseconds} ms {error}");
            // Back to 16 kHz, in tenths of a second, with quiet between, as the page sends it.
            var bytes = pcm.ToArray();
            int n = (int)(bytes.Length / 2 * 16000L / rate);
            var at16 = new byte[n * 2];
            for (int i = 0; i < n; i++) BitConverter.TryWriteBytes(at16.AsSpan(i * 2), BitConverter.ToInt16(bytes, (int)Math.Min(bytes.Length / 2 - 1, i * (long)rate / 16000) * 2));
            string heard = "";
            int live = 0;
            var d = new Voice.Dictation(p => Voice.VoiceEngine.Hear(p), (t, quiet, done) => { if (t != heard && !done) live++; heard = t; });
            foreach (var piece in at16.Chunk(3200).Concat(Enumerable.Repeat(new byte[3200], 12))) { d.Add(piece); await Task.Delay(100); }
            await d.Finish();
            Check(heard.Contains("raining in London") && heard.Contains("Program.cs"), $"dictated live ({live} updates): {heard}");
            log.Add($"engine memory: {System.Diagnostics.Process.GetProcessesByName("orpheus-voice").Select(p => p.WorkingSet64 / 1048576).DefaultIfEmpty().Max()} MB");

            w.Navigate("Dashboard");
            await Task.Delay(6000);
            var v = FindAll<Views.Pages.DashView>(w).First();
            await v.TestScript("window.__errs=[];window.__lv=0;addEventListener('error',e=>__errs.push(e.message));{const c=console.error;console.error=(...a)=>{__errs.push(a.join(' '));c(...a)}};{const l=swarm.level;swarm.level=x=>{if(st.voice==='talking')__lv=Math.max(__lv,x);l(x)}}");
            Check(await v.TestScript("document.querySelectorAll('.w-hero .word button').length===1&&document.querySelector('.w-hero .st').textContent==='Click to talk'") == "true", "at rest there is only Click to talk");
            await v.TestScript("read()");
            for (int i = 0; i < 40 && await v.TestScript("__lv>.1") != "true"; i++) await Task.Delay(250); // the engine may be starting
            Check(await v.TestScript("st.voice==='talking'&&__lv>.1") == "true", "reading out what's new talks, and the Swarm moves with the sound: " + await v.TestScript("st.voice+' '+__lv.toFixed(2)"));
            await v.TestPicture(Path.Combine(dir, "Voice-talking.png"));
            await v.TestClick(".w-hero canvas");
            await Task.Delay(300);
            Check(await v.TestScript("st.voice") == "\"idle\"", "clicking the Swarm stops it");
            await v.TestScript("voiceDialog()");
            await Task.Delay(500);
            await v.TestPicture(Path.Combine(dir, "Voice-options.png"));
            await v.TestScript("document.querySelector('dialog').close()");

            // Called off by voice, held once you click in the box, and quicker under the pointer.
            await v.TestScript("window.__feed=(text,quiet)=>heard({text,quiet,done:false});window.__sent=[];window.__send=submit");
            async Task Ask() { await v.TestScript("quiet(true)"); await v.TestClick(".w-hero canvas"); await Task.Delay(400); }
            await Ask();
            Check(await v.TestScript("!document.querySelector('.ask button')&&getComputedStyle($('ask')).backgroundColor==='rgba(0, 0, 0, 0)'") == "true", "asking is one see-through box with no buttons");
            await v.TestScript("__feed('What is the weather, never mind.',1.2)");
            Check(await v.TestScript("st.voice==='idle'&&!st.qa") == "true", "saying never mind cancels");
            await Ask();
            await v.TestScript("__feed('Cancel my three o clock reminder',1.2)");
            Check(await v.TestScript("st.voice") == "\"listening\"", "but not a question that only starts with cancel");
            await v.TestClick("#ask");
            await Task.Delay(200);
            await v.TestScript("__feed('Cancel my three o clock reminder',9)");
            await Task.Delay(500);
            Check(await v.TestScript("st.voice==='listening'&&mic.held&&!mic.on&&$('ask').value.startsWith('Cancel my')") == "true", "once you click in the box it stops listening, keeps the words and waits");
            await v.TestPicture(Path.Combine(dir, "Voice-typing.png"));
            await v.TestScript("$('ask').value='';$('ask').dispatchEvent(new Event('input',{bubbles:true}));quiet(true)");
            Check(await v.TestScript("(()=>{const b=['Never mind','Cancel.','Um, forget it','What time is it? Actually never mind.','Stop listening','Cancel that, please'],g=['Cancel my alarm','Stop the music in the kitchen','Remind me to cancel that','What does never mind the gap mean','Forget it was raining'];mic.held=false;mic.text='x';const r=b.filter(x=>!calledOff(x)).concat(g.filter(calledOff));mic.text='';return r.join('|')})()") == "\"\"", "the ways of calling it off, and what only sounds like one");
            await v.TestScript("{const c=document.querySelector('.w-hero canvas'),b=c.getBoundingClientRect();c.dispatchEvent(new PointerEvent('pointermove',{bubbles:true,clientX:b.left+b.width*c.dataset.cx,clientY:b.top+b.height*c.dataset.cy}))}");
            await Task.Delay(2500);
            var fast = await v.TestScript("swarm.pace().toFixed(2)");
            await v.TestScript("ptr.on=null");
            await Task.Delay(2500);
            Check(fast == "\"1.33\"" && await v.TestScript("swarm.pace().toFixed(2)") == "\"1.00\"", "a third faster under the pointer, and back again: " + fast);

            await v.TestScript("__lv=0");
            await v.TestClick(".w-hero canvas");
            string box = "";
            for (int i = 0; i < 24 && await v.TestScript("st.voice") == "\"listening\""; i++)
            {
                await Task.Delay(500);
                if (await v.TestScript("$('ask')?.value||''") is { Length: > 2 } t) box = t;
                if (i == 6) await v.TestPicture(Path.Combine(dir, "Voice-listening.png"));
            }
            Check(box.Length > 4, "the page heard: " + box + "  (" + await v.TestScript("mic.note") + ")");
            Check(await v.TestScript("st.voice") is "\"thinking\"" or "\"talking\"", "it was sent by itself once the talking stopped");
            await v.TestPicture(Path.Combine(dir, "Voice-thinking.png"));
            sw.Restart();
            long talks = 0;
            for (int i = 0; i < 160 && await v.TestScript("st.voice==='idle'") != "true"; i++) { await Task.Delay(250); if (talks == 0 && await v.TestScript("st.voice==='talking'") == "true") { talks = sw.ElapsedMilliseconds; await v.TestPicture(Path.Combine(dir, "Voice-answer.png")); } }
            Check(await v.TestScript("!!st.qa?.a&&!st.qa.err&&__lv>.1") == "true", $"Claude answered aloud (first sound after {talks / 1000.0:F1} s): " + await v.TestScript("st.qa?.a+' '+(st.qa?.err||'')"));
            await v.TestPicture(Path.Combine(dir, "Voice-heard.png"));
            await Task.Delay(3200);
            Check(await v.TestScript("!st.qa&&!!st.last?.a&&document.querySelector('.w-hero .st')?.textContent==='Click to talk'&&!document.querySelector('.w-hero .ans')") == "true", "a heard answer goes, and it says Click to talk again");
            await v.TestPicture(Path.Combine(dir, "Voice-after.png"));
            await v.TestScript("showLast()");
            await Task.Delay(3200);
            Check(await v.TestScript("!!document.querySelector('.w-hero .ans')?.textContent") == "true", "the last answer can be shown again, and stays");
            await v.TestPicture(Path.Combine(dir, "Voice-last.png"));
            await v.TestScript("quiet(true)");
            Check(await v.TestScript("mic.on===false&&mic.stream===null") == "true", "the microphone is off again");
            Voice.VoiceEngine.Stop();
            await Task.Delay(500);
            Check(!Voice.VoiceEngine.Running, "the engine closes and gives its memory back");
            log.Add("page errors: " + await v.TestScript("__errs.join(' | ')"));
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        finally { File.WriteAllLines(Path.Combine(dir, "voice.txt"), log); }
    }

    /// <summary>ORPHEUS_TEST_DASH=focal: picks focal colours in Settings on a few themes, and looks for them on the dashboard.</summary>
    static async Task FocalTest(MainWindow w, string dir)
    {
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add($"{(ok ? "pass" : "FAIL")}  {what}");
        try
        {
            w.Navigate("Dashboard");
            await Task.Delay(6000);
            var v = FindAll<Views.Pages.DashView>(w).First();
            var t = ConfigService.Current.Theme;
            async Task<string> Page() { await Task.Delay(400); return (await v.TestScript("getComputedStyle(document.documentElement).getPropertyValue('--hub-accent-3').trim().toUpperCase()")).Trim('"'); }
            foreach (var name in new[] { "Graphite", "Ember", "Forest", "Paper" })
            {
                t.CopyColorsFrom(ThemePresets.Find(name)!);
                ThemeService.Apply(t);
                w.Navigate("Settings");
                await Task.Delay(500);
                var s = FindAll<Views.Pages.SettingsView>(w).First();
                s.LoadValues();
                Color Acc() => ThemeService.ParseColor(t.Accent, Colors.Gray);
                Color Acc2() => ThemeService.ParseColor(t.Accent2, Colors.Gray);
                bool Ok(string hex) => Helpers.ChartColors.FocalAllowed(ThemeService.ParseColor(hex, Colors.Gray), Acc(), Acc2());
                var auto = ThemeService.ToHex(((SolidColorBrush)ThemeService.Brush("Accent3Brush")).Color);
                Check(t.Accent3 == null && Ok(auto), $"{name}: Auto is {auto}");
                var second = s.TestFocalClick(2);
                Check(second == t.Accent3 && Ok(second) && await Page() == second, $"{name}: a suggestion ({second}) reaches the page");
                var slid = await s.TestFocalSlide(1);
                Check(slid == t.Accent3 && Ok(slid), $"{name}: the slider's end is {slid}");
                var (got, note) = s.TestFocal(t.Accent);
                Check(got == t.Accent3 && Ok(got) && got != t.Accent && note.Contains("too close"), $"{name}: its own accent {t.Accent} isn't allowed: {note}");
                s.TestFocalPanel.BringIntoView(new Rect(0, -120, 10, s.TestFocalPanel.ActualHeight + 160));
                await Task.Delay(400);
                CaptureScreen(w, Path.Combine(dir, $"Focal-{name}.png"));
                Check(s.TestFocal("#808080").Note.Contains("Greys") && t.Accent3 == null, $"{name}: grey goes back to Auto");
                Check(s.TestFocal("banana").Note.Contains("isn't a colour"), $"{name}: nonsense is refused");
                s.TestFocalClick(3);
                w.Navigate("Dashboard");
                await Task.Delay(900);
                CaptureScreen(w, Path.Combine(dir, $"Dash-{name}.png"));
            }
            // A new accent can make the chosen colour break the rule: it's shown moved.
            t.Accent = t.Accent3!;
            ThemeService.Apply(t);
            var shown = ((SolidColorBrush)ThemeService.Brush("Accent3Brush")).Color;
            Check(Helpers.ChartColors.FocalAllowed(shown, ThemeService.ParseColor(t.Accent, Colors.Gray), ThemeService.ParseColor(t.Accent2, Colors.Gray)), $"a new accent moves it to {ThemeService.ToHex(shown)}");
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        finally { File.WriteAllLines(Path.Combine(dir, "focal.txt"), log); }
    }

    static async Task LooksTest(MainWindow w, string dir, Views.Pages.DashView v, List<string> log, Action<bool, string> Check)
    {
        {
            w.Navigate("Dashboard");
            await Task.Delay(1500);
            {
                // How hard it works at full size: frames a second, and this window's share of one processor core.
                w.WindowState = WindowState.Maximized;
                await Task.Delay(5000);
                static double Cpu() => System.Diagnostics.Process.GetProcessesByName("msedgewebview2").Append(System.Diagnostics.Process.GetCurrentProcess()).Sum(p => { try { return p.TotalProcessorTime.TotalSeconds; } catch (Exception) { return 0; } });
                double c0 = Cpu();
                await v.TestScript("{window.__n=0;const f=()=>{__n++;requestAnimationFrame(f)};f()}");
                await Task.Delay(5000);
                log.Add($"full size ({await v.TestScript("innerWidth+'x'+innerHeight+' '+st.tier")}): {double.Parse(await v.TestScript("__n")) / 5:F0} frames a second, {(Cpu() - c0) / 5:P0} of one core (every WebView2 on this PC)");
                CaptureScreen(w, Path.Combine(dir, "Full.png"));
                w.Navigate("Today");
                await Task.Delay(700);
                CaptureScreen(w, Path.Combine(dir, "Full-today.png"));
                w.Navigate("Dashboard");
                w.WindowState = WindowState.Normal;
                await Task.Delay(800);
            }
            var was = ConfigService.Current.Theme.Clone();
            foreach (var preset in ThemePresets.All)
            {
                ConfigService.Current.Theme.CopyColorsFrom(preset);
                ThemeService.Apply(ConfigService.Current.Theme);
                await Task.Delay(900);
                var got = await v.TestScript("getComputedStyle(document.documentElement).getPropertyValue('--hub-accent').trim().toUpperCase()");
                Check(got.Trim('"') == preset.Accent.ToUpperInvariant(), $"{preset.Name} reaches the page ({got})");
                CaptureScreen(w, Path.Combine(dir, $"Theme-{preset.Name}.png"));
                // Glass: the panels with nothing on them, to measure the text colours against the worst of what shows through.
                await v.TestScript("{const s=document.createElement('style');s.id='bare';s.textContent='.card>*,.word>*{visibility:hidden!important}';document.head.append(s)}");
                await Task.Delay(250);
                await v.TestPicture(Path.Combine(dir, $"Bare-{preset.Name}.png"));
                File.WriteAllText(Path.Combine(dir, $"Bare-{preset.Name}.json"), JsonSerializer.Deserialize<string>(await v.TestScript("(()=>{const px=(c,k)=>{const d=document.createElement('i');d.style.color=c;k.append(d);const x=getComputedStyle(d).color;d.remove();const g=document.createElement('canvas').getContext('2d');g.fillStyle=x;g.fillRect(0,0,1,1);return [...g.getImageData(0,0,1,1).data].slice(0,3)};return JSON.stringify([...document.querySelectorAll('#'+st.page+' .card')].filter(c=>!c.hidden&&!c.matches('.core,.hero')).map(c=>{const r=c.getBoundingClientRect();return {id:c.dataset.id,r:[r.left,r.top,r.right,r.bottom],w:innerWidth,c:Object.fromEntries(['text','text-2','sub','faint','a3','up','down','a1'].map(n=>[n,px(`var(--${n})`,c)]))}}))})()")) ?? "");
                await v.TestScript("document.getElementById('bare').remove()");
            }
            ConfigService.Current.Theme = was;
            ThemeService.Apply(was);
            foreach (var pair in Helpers.HubFonts.Pairings)
            {
                (was.HeadingFont, was.FontFamily, was.NumberFont) = (pair.Heading, pair.Text, pair.Numbers);
                ThemeService.Apply(was);
                w.Navigate("Dashboard");
                await Task.Delay(1300);
                CaptureScreen(w, Path.Combine(dir, $"Fonts-{pair.Name}.png"));
                log.Add($"{pair.Name}: cut-off labels " + await v.TestScript(CutOff));
            }
        }
        log.Add("page errors: " + await v.TestScript("__errs.join(' | ')"));
    }

    /// <summary>
    /// The Sessions tab and projects. Reading and permissions are checked on made-up files; then a real Claude conversation is
    /// started with a code word, reopened on the Claude page, and a second one in the same project is asked for the word.
    /// </summary>
    static async Task SessionsTest(MainWindow w, string dir)
    {
        var log = new List<string>();
        void Check(bool ok, string what) { log.Add((ok ? "pass  " : "FAIL  ") + what); File.WriteAllLines(Path.Combine(dir, "sessions.txt"), log); }
        var root = Path.Combine(dir, "projects");
        Orpheus.Sessions.SessionIndex.TestRoot = root;
        string Make(string folder, string entry, string title, params (string Role, string Text)[] said)
        {
            var id = Guid.NewGuid().ToString();
            var d = Path.Combine(root, new string(folder.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray()));
            Directory.CreateDirectory(d);
            string Js(object o) => System.Text.Json.JsonSerializer.Serialize(o);
            var lines = new List<string> { Js(new { type = "mode", sessionId = id }) };
            lines.Add(Js(new { type = "user", isMeta = true, cwd = folder, entrypoint = entry, message = new { role = "user", content = "hidden caveat" } }));
            foreach (var (role, text) in said)
                lines.Add(Js(new { type = role, cwd = folder, entrypoint = entry, message = new { role, content = new object[] { new { type = "text", text }, new { type = "tool_use", name = "secret tool output" } } } }));
            if (title.Length > 0) lines.Add(Js(new { type = "ai-title", aiTitle = title, sessionId = id }));
            File.WriteAllText(Path.Combine(d, id + ".jsonl"), string.Join("\n", lines) + "\n");
            return "claude:" + id;
        }
        var code = Orpheus.Claude.ClaudeCode.WorkingFolder;
        var a = Make(code, "cli", "Plan the garden", ("user", "<system-reminder>noise</system-reminder>Where should the shed go?"), ("assistant", "By the north fence. " + new string('x', 60_000)), ("user", "And the pond?"), ("assistant", "Beside the apple tree."));
        var b = Make(@"C:\Code\Orpheus", "claude-vscode", "", ("user", "Second one, untitled"), ("assistant", "ok"));
        var shift = Make(@"C:\Code\_nightshift-worktrees\x-1", "sdk-cli", "Job", ("user", "do it"));
        Make(code, "cli", ""); // opened, never used
        var chat = new LocalAi.Conversation { Messages = { new() { Role = "user", Content = "Private local question" }, new() { Role = "assistant", Content = "Private answer", Model = "qwen3.5:4b" } } };
        LocalAi.ChatStore.Save(chat);
        var local = "local:" + chat.Id;
        var all = Orpheus.Sessions.SessionIndex.List(true, true);
        Check(all.Count == 4 && all.Single(s => s.Key == a).Title == "Plan the garden" && all.Single(s => s.Key == b) is { Title: "Second one, untitled", Source: "VS Code" }
              && all.Single(s => s.Key == shift).Background, "lists sessions with titles and where they came from, and skips unused ones");
        Check(Orpheus.Sessions.SessionIndex.ClaudeFile("..\\..\\x") == null, "ids that aren't ids are refused");

        var (me, p) = (Make(code, "cli", "Me", ("user", "hi")), new Orpheus.Sessions.WorkProject { Name = "Garden \"A\" & more", About = "Make it low effort." });
        Check(Orpheus.Sessions.ProjectTools.List(me).Contains("isn't in a project"), "no project, nothing to read");
        Orpheus.Sessions.WorkProjects.Add(p);
        foreach (var k in new[] { me, a, local }) Orpheus.Sessions.WorkProjects.Move(k, p, Orpheus.Sessions.SessionIndex.Find(k));
        var list = Orpheus.Sessions.ProjectTools.List(me);
        Check(list.Contains(a) && !list.Contains(b) && !list.Contains("Private") && list.Contains("1 Local AI chat"), "Claude sees its project only, and not the local chats");
        Check(Orpheus.Sessions.ProjectTools.Intro(me) is var intro && intro.Contains("low effort") && intro.Contains("Plan the garden") && !intro.Contains("Private"), "the project is introduced to Claude");
        var (end, _) = await Orpheus.Sessions.ProjectTools.Read(me, a, "");
        var (start, _) = await Orpheus.Sessions.ProjectTools.Read(me, "plan the garden", "1");
        Check(end.Contains("apple tree") && start.Contains("Where should the shed go?") && !(end + start).Contains("noise") && !(end + start).Contains("hidden caveat") && !(end + start).Contains("secret tool"), "reads a long session in parts, without the noise");
        Check((await Orpheus.Sessions.ProjectTools.Read(me, b, "")).Item2 && (await Orpheus.Sessions.ProjectTools.Read(me, local, "")).Item2 && (await Orpheus.Sessions.ProjectTools.Read(b, a, "")).Item2, "sessions outside the project, and private local chats, are refused");
        Check((await Orpheus.Sessions.ProjectTools.Search(me, "pond apple")).Item1 is var hit && hit.Contains("apple tree") && !hit.Contains("Private"), "search finds passages");
        p.ShareLocal = true;
        Check((await Orpheus.Sessions.ProjectTools.Read(me, local, "")).Item1.Contains("Private answer"), "local chats can be read once you allow it");
        p.ShareLocal = false;
        var told = await Orpheus.Sessions.ProjectTools.ForLocal(local, [a, b], 8192);
        Check(told != null && told.Contains("low effort") && told.Contains("apple tree") && told.Contains("shed go") && !told.Contains("Second one") && told.Length < 11_000, $"a local model is shown the referenced session, shortened ({told?.Length} characters)");
        Orpheus.Sessions.WorkProjects.Rename(a, "Garden plan");
        Check(File.ReadAllText(Path.Combine(ConfigService.DataDir, "projects.json")).Contains("Garden plan"), "projects and names are saved");

        // Kept for a year: Claude Code's own file goes, the project's copy stays, and it comes back when it's opened.
        await Orpheus.Sessions.WorkProjects.KeepSessions();
        string live = Orpheus.Sessions.SessionIndex.LiveFile(a[7..])!, whole = File.ReadAllText(live);
        File.AppendAllText(live, "\n");
        Check(Orpheus.Sessions.SessionArchive.File(a[7..]) is { } keptFile && File.ReadAllText(keptFile) == whole + "\n" && Orpheus.Sessions.SessionArchive.File(b[7..]) == null, "a project's session is held on to, and stays in step");
        File.SetLastWriteTimeUtc(live, DateTime.UtcNow.AddDays(-300));
        File.Delete(live);
        await Orpheus.Sessions.WorkProjects.KeepSessions();
        Check(Orpheus.Sessions.SessionIndex.List(true, false).Count(s => s.Key == a) == 1 && (await Orpheus.Sessions.ProjectTools.Read(me, a, "")).Item1.Contains("apple tree"), "300 days on, with Claude Code's copy gone, it's still listed and readable");
        Orpheus.Sessions.SessionArchive.GiveBack(a[7..], code);
        Check(Orpheus.Sessions.SessionIndex.LiveFile(a[7..]) is { } back && File.GetLastWriteTimeUtc(back) > DateTime.UtcNow.AddMinutes(-1), "opening it gives it back to Claude Code");
        File.SetLastWriteTimeUtc(Orpheus.Sessions.SessionIndex.LiveFile(a[7..])!, DateTime.UtcNow.AddDays(-366));
        var goner = Orpheus.Sessions.SessionIndex.LiveFile(a[7..])!;
        File.Copy(goner, goner + ".keep");
        File.Delete(goner);
        await Orpheus.Sessions.WorkProjects.KeepSessions();
        Check(Orpheus.Sessions.SessionArchive.File(a[7..]) == null, "after a year unused it's let go");
        File.Move(goner + ".keep", goner);
        var spare = Make(code, "cli", "Spare", ("user", "delete me"));
        Orpheus.Sessions.WorkProjects.Move(spare, p, Orpheus.Sessions.SessionIndex.Find(spare));
        await Orpheus.Sessions.WorkProjects.KeepSessions();
        Check(Orpheus.Sessions.SessionArchive.File(spare[7..]) != null && Orpheus.Sessions.SessionArchive.Delete(spare[7..]) == null && Orpheus.Sessions.SessionIndex.ClaudeFile(spare[7..]) == null, "deleting takes both copies");
        Orpheus.Sessions.WorkProjects.Forget(spare);

        // The Local AI page with its tab.
        LocalAi.Ollama.Offline = true;
        var local2 = w.LocalAiPage;
        local2.OpenChat(chat.Id);
        w.Navigate("LocalAI");
        await Task.Delay(2500);
        var panel = FindAll<Controls.SessionPanel>(local2).Single();
        Check(FindAll<System.Windows.Controls.Button>(panel).Any(x => (x.ToolTip as string)?.StartsWith("Garden plan") == true), "the renamed session is in the tab");
        Render(w, Path.Combine(dir, "Sessions-local.png"));

        // A real local model, if Ollama is running: does it use the session it was pointed at?
        LocalAi.Ollama.Offline = false;
        try
        {
            var model = LocalAi.LocalModels.DefaultFor(false, await LocalAi.Ollama.Tags());
            if (model != null)
            {
                var sb = new StringBuilder();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double first = 0;
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(110));
                await LocalAi.Ollama.Chat(model, [new("system", told!), new("user", "Where did we decide the pond should go? One short sentence.")],
                    t => { if (first == 0) first = clock.Elapsed.TotalSeconds; sb.Append(t); }, _ => { }, stop.Token);
                Check(sb.ToString().Contains("apple", StringComparison.OrdinalIgnoreCase), $"{model} used the referenced session (first word after {first:F0} s): {sb}");
            }
        }
        catch (Exception ex) { log.Add("no local model test: " + ex.Message); }
        LocalAi.Ollama.Offline = true;

        // Real conversations from here on.
        Orpheus.Sessions.SessionIndex.TestRoot = null;
        Orpheus.Claude.HubMcpServer.Start();
        var word = "marmalade-" + Random.Shared.Next(1000, 9999);
        var made = new List<string>();
        async Task<string> Run(string id, string ask, params string[] more)
        {
            made.Add(id);
            var psi = new System.Diagnostics.ProcessStartInfo(Orpheus.Claude.ClaudeCode.FindExe()!) { WorkingDirectory = code, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true, StandardOutputEncoding = System.Text.Encoding.UTF8 };
            foreach (var x in new[] { "-p", ask, "--session-id", id, "--model", "haiku" }.Concat(more)) psi.ArgumentList.Add(x);
            foreach (var (k, v) in Orpheus.Claude.ClaudeCode.CleanEnvironment()) if (v == null) psi.Environment.Remove(k);
            using var proc = System.Diagnostics.Process.Start(psi)!;
            proc.StandardInput.Close();
            var text = await proc.StandardOutput.ReadToEndAsync();
            await proc.WaitForExitAsync();
            return text.Trim();
        }
        string one = Guid.NewGuid().ToString(), two = Guid.NewGuid().ToString();
        var said1 = await Run(one, $"We picked the code word {word} for the shed door. Reply with just: noted.");
        var info = Orpheus.Sessions.SessionIndex.Find("claude:" + one);
        Check(info != null && Orpheus.Sessions.SessionIndex.SameFolder(info.Folder, code), $"a real session is found: \"{info?.Title}\" ({said1})");
        Orpheus.Sessions.WorkProjects.Move("claude:" + one, p, info);
        Orpheus.Sessions.WorkProjects.Move("claude:" + two, p);
        var launch = Orpheus.Claude.ClaudeCode.BuildLaunch(two)!.Value.Args;
        var cfg = launch[launch.IndexOf("--mcp-config") + 1];
        var answer = await Run(two, "What code word did we pick for the shed door? Use the orpheus project tools to look it up. Reply with just the word.", "--mcp-config", cfg, "--strict-mcp-config",
            "--allowedTools", "mcp__orpheus__project_sessions,mcp__orpheus__project_session_read,mcp__orpheus__project_search");
        Check(answer.Contains(word), $"a second session looked the word up in the first: \"{answer}\"");

        // The page picks the first one up.
        w.OpenSession("claude:" + one);
        await Task.Delay(9000);
        CaptureScreen(w, Path.Combine(dir, "Sessions-claude.png"));
        var shown = await FindAll<Views.Pages.ClaudeView>(w).Single().TestScreen();
        Check(shown.Contains(word), "and shows what was said: " + shown);
        Check(w.ClaudeSession == "claude:" + one && ConfigService.Current.Sessions.LastClaude == one, "the Claude page opened it");
        var tab = FindAll<Controls.SessionPanel>(FindAll<Views.Pages.ClaudeView>(w).Single()).Single();
        FindAll<System.Windows.Controls.Button>(tab).First(x => (x.ToolTip as string)?.StartsWith("New chat in Garden") == true)
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Task.Delay(7000);
        shown = await FindAll<Views.Pages.ClaudeView>(w).Single().TestScreen();
        Check(w.ClaudeSession is { } fresh && fresh != "claude:" + one && Orpheus.Sessions.WorkProjects.Of(fresh) == p && shown.Contains("Claude Code v") && !shown.Contains(word), "a new chat starts in the project: " + shown.Length);
        Check(p.Collapsed == false, "the new-chat button doesn't fold the project");
        w.WindowState = WindowState.Normal;
        w.Width = 1000;
        await Task.Delay(1500);
        CaptureScreen(w, Path.Combine(dir, "Sessions-narrow.png"));
        File.WriteAllLines(Path.Combine(dir, "made.txt"), made);
    }

    static async Task CaptureLocalAi(MainWindow w, string dir)
    {
        LocalAi.NightShiftCli.TestExe = "nightshift.exe (capture)";
        LocalAi.ChatStore.InMemory = true;
        var log = new System.Text.StringBuilder();
        w.Navigate("LocalAI");
        await Task.Delay(900);
        Render(w, Path.Combine(dir, "LocalAI-offline.png"));
        var page = w.LocalAiPage;
        page.ShowSample(false);
        await Task.Delay(700);
        Render(w, Path.Combine(dir, "LocalAI.png"));
        // The short window size (as in the dashboard captures), whatever state the window was saved in.
        {
            var state = w.WindowState;
            double ow = w.Width, oh = w.Height;
            w.WindowState = WindowState.Normal;
            w.Width = 1020; w.Height = 560;
            await Task.Delay(900);
            Render(w, Path.Combine(dir, "LocalAI-short.png"));
            w.Width = ow; w.Height = oh;
            w.WindowState = state;
            await Task.Delay(600);
        }

        // The queue form (Claude, then local) and the queue list, from sample Night Shift output.
        async Task Dialog(string title, string file, Func<Window, Task>? more = null)
        {
            Window? win = null;
            for (int i = 0; i < 60 && win == null; i++)
            {
                await Task.Delay(100);
                win = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.Title == title && x.IsVisible);
            }
            if (win == null) { log.AppendLine("FAIL: no dialog " + title); return; }
            await Task.Delay(1200);
            Render(win, Path.Combine(dir, file));
            if (more != null) await more(win);
            win.Close();
        }
        var form = Dialog("Queue as Night Shift job", "LocalAI-queue-claude.png", async win =>
        {
            if (FindAll<System.Windows.Controls.RadioButton>(win).FirstOrDefault(r => r.Content as string == "Local model") is { } local)
            {
                local.IsChecked = true;
                await Task.Delay(600);
                Render(win, Path.Combine(dir, "LocalAI-queue-local.png"));
            }
        });
        page.QueueJobForTest();
        await form;
        var queue = Dialog("Night Shift queue", "LocalAI-queue-list.png");
        page.ShowQueueForTest();
        await queue;
        page.ShowSample(true);
        await Task.Delay(700);
        Render(w, Path.Combine(dir, "LocalAI-uncensored.png"));

        var menu = new System.Windows.Controls.Border { Child = page.ModelMenuPreview(), Width = 520 };
        menu.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, "SurfaceSolidBrush");
        menu.Measure(new Size(520, double.PositiveInfinity));
        menu.Arrange(new Rect(menu.DesiredSize));
        menu.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth), (int)Math.Ceiling(menu.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        rtb.Render(menu);
        SavePng(rtb, Path.Combine(dir, "LocalAI-models.png"));

        w.Navigate("Settings:LocalAi");
        await Task.Delay(1200);
        Render(w, Path.Combine(dir, "Settings-localai.png"));

        // Checks that don't need eyes: grouping, Markdown blocks, and Night Shift arguments kept apart.
        void Check(bool ok, string what) => log.AppendLine((ok ? "pass: " : "FAIL: ") + what);
        Check(LocalAi.LocalModels.IsUncensored("huihui_ai/qwen3.5-abliterated:9b") && LocalAi.LocalModels.IsUncensored("someone/llama-abliterated")
              && !LocalAi.LocalModels.IsUncensored("qwen3.5:4b") && !LocalAi.LocalModels.IsUncensored("gemma4:26b"), "efficient/uncensored grouping");
        var blocks = LocalAi.Markdown.ToBlocks("# Title\n\nSome **bold** and `code`.\n\n- a\n- b\n  - nested\n\n```\nx = 1\n```\n\n> quote\n\n| a | b |\n|---|---|\n").ToList();
        Check(blocks.Count == 6 && blocks[0] is System.Windows.Documents.Paragraph && blocks[2] is System.Windows.Documents.List
              && blocks[4] is System.Windows.Documents.Section, $"Markdown blocks ({string.Join(", ", blocks.Select(b => b.GetType().Name))})");
        var tricky = "Fix \"quotes\" & pipes | ; rm -rf --prompt x";
        var args = LocalAi.NightShiftCli.LocalArgs(new LocalAi.NightShiftCli.LocalJob { Task = "summarise", Title = tricky, Text = "text\nwith lines", MaxWords = 120, RunNow = true });
        Check(args.Contains(tricky) && args.Contains("text\nwith lines") && args[0] == "add" && args[1] == "--local" && args.Contains("--run")
              && args[args.IndexOf("--origin") + 1] == "you (Orpheus)", "local job arguments: " + string.Join(" ¦ ", args));
        var research = LocalAi.NightShiftCli.LocalArgs(new LocalAi.NightShiftCli.LocalJob { Task = "research", Title = "Q", Text = "Why?", Profile = "uncensored", Model = "huihui_ai/qwen3.5-abliterated:9b" });
        Check(research.Contains("--question") && !research.Contains("--text") && research.Contains("uncensored"), "research job arguments: " + string.Join(" ¦ ", research));
        Check(LocalAi.Ollama.IsValidName("huihui_ai/qwen3.5-abliterated:9b") && !LocalAi.Ollama.IsValidName("x; rm") && !LocalAi.Ollama.IsValidName(""), "model name check");
        Check(!LocalAi.LocalModels.Fits(new LocalAi.OllamaModel("big", 17_000_000_000, "", "", ""), 12_000_000_000, false)
              && LocalAi.LocalModels.Fits(new LocalAi.OllamaModel("small", 3_400_000_000, "", "", ""), 12_000_000_000, false), "fits in free RAM");
        Check(LocalAi.NightShiftCli.Projects().All(p => Directory.Exists(Path.Combine(p, ".git")) || File.Exists(Path.Combine(p, ".git"))), $"project picker ({LocalAi.NightShiftCli.Projects().Count} repos)");
        File.WriteAllText(Path.Combine(dir, "localai.txt"), log.ToString());
        LocalAi.NightShiftCli.TestExe = null;
    }

    /// <summary>Settings → Link and its dialogs with made-up PCs. Only with a scratch data folder, as it writes link.json.</summary>
    static async Task CaptureLink(MainWindow w, string dir)
    {
        if (!ConfigService.IsScratch) return;
        var node = Link.LinkService.Node;
        var peer = new Link.LinkPeer { Id = new string('a', 32), Name = "OLD-LAPTOP", Address = "100.101.102.103", Port = 47811, PairedAt = DateTime.UtcNow, LastSeen = DateTime.UtcNow.AddMinutes(-4) };
        var modules = ConfigService.Current.Modules;
        var added = new[] { ("finigan", "Finigan"), ("momentum", "Momentum"), ("scholar", "Scholar"), ("guardian", "Guardian") }
            .Where(x => modules.All(m => m.Id != x.Item1)).Select(x => new ModuleEntry { Id = x.Item1, Name = x.Item2, Folder = Path.Combine(dir, x.Item1) }).ToList();
        modules.AddRange(added);
        node.Update(s =>
        {
            s.Enabled = true;
            s.PcName = "NEW-LAPTOP";
            s.Peers = [peer];
            s.Log =
            [
                new() { At = DateTime.Now, Module = "Finigan", What = "received", Pc = peer.Name, Bytes = 4_200_000, FromVersion = 6, ToVersion = 7 },
                new() { At = DateTime.Now.AddHours(-2), Module = "Momentum", What = "sent", Pc = peer.Name, Bytes = 310_000, ToVersion = 12 },
                new() { At = DateTime.Now.AddHours(-3), Module = "Scholar", What = "failed", Pc = peer.Name, Note = "The connection dropped part-way." },
            ];
        });
        w.Navigate("Settings:Link");
        await Task.Delay(1200);
        Render(w, Path.Combine(dir, "Settings-link.png"));
        if (FindAll<Views.Pages.SettingsView>(w).FirstOrDefault()?.Content is System.Windows.Controls.ScrollViewer sv)
        {
            sv.ScrollToVerticalOffset(sv.VerticalOffset + 620);
            await Task.Delay(400);
            Render(w, Path.Combine(dir, "Settings-link-2.png"));
        }

        async Task Shot(string title, string file)
        {
            for (int i = 0; i < 60; i++)
            {
                await Task.Delay(100);
                if (Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.Title == title && x.IsVisible) is not { } win) continue;
                await Task.Delay(700);
                Render(win, Path.Combine(dir, file));
                win.Close();
                return;
            }
        }
        Link.CopyInfo Copy(long version, long bytes, int daysAgo) => new() { Version = version, Bytes = bytes, Files = 1, Hash = version.ToString(), Modified = version == 0 ? default : DateTime.UtcNow.AddDays(-daysAgo) };
        Link.LinkModule Mod(string name) => new(name.ToLowerInvariant(), name, dir, false);
        var review = Shot("Sync with OLD-LAPTOP", "Link-review.png");
        Views.Dialogs.LinkDialogs.ShowReview(w, peer,
        [
            (Mod("Finigan"), Copy(1, 90_000, 1), Copy(1, 4_200_000, 9), Link.LinkCompare.FirstSync),
            (Mod("Momentum"), Copy(1, 310_000, 2), Copy(1, 290_000, 12), Link.LinkCompare.FirstSync),
            (Mod("Scholar"), Copy(0, 0, 0), Copy(1, 18_400_000, 20), Link.LinkCompare.FirstSync),
            (Mod("Quizzler"), Copy(3, 120_000, 3), Copy(3, 120_000, 3), Link.LinkCompare.Same),
        ], ["Covr"]);
        await review;
        var conflict = Shot("Finigan changed on both PCs", "Link-conflict.png");
        Views.Dialogs.LinkDialogs.Choose(w, "Finigan", new Link.LinkOutcome(Link.LinkOutcomeKind.NeedsChoice, peer) { Ours = Copy(8, 4_300_000, 0), Theirs = Copy(9, 4_250_000, 1), Compare = Link.LinkCompare.Conflict });
        await conflict;
        var code = Shot("Pair another PC", "Link-code.png");
        Views.Dialogs.LinkDialogs.ShowCode(w);
        await code;
        node.Update(s => { s.Enabled = false; s.Peers.Clear(); s.Log.Clear(); });
        foreach (var a in added) modules.Remove(a);
        await LinkedModuleStart(w, dir);
    }

    /// <summary>
    /// The real path a module takes when you open it, with a second PC's end on loopback: its page is opened, the newer
    /// data is fetched before its program runs, and the title bar says so. (The program is whoami.exe, so the start itself fails.)
    /// </summary>
    static async Task LinkedModuleStart(MainWindow w, string dir)
    {
        var log = new StringBuilder();
        void Check(bool ok, string what) => log.AppendLine((ok ? "pass: " : "FAIL: ") + what);
        ConfigService.Current.Notifications.WindowsPopups = false;
        string Project(string pc)
        {
            var p = Path.Combine(dir, "linked", pc);
            if (Directory.Exists(p)) Directory.Delete(p, true);
            Directory.CreateDirectory(p);
            File.WriteAllText(Path.Combine(p, "manifest.json"), """{"manifestVersion":1,"id":"linkdemo","name":"Link demo","backend":{"kind":"exe","command":["whoami.exe"]},"ui":{"iframe":{"path":"/"}}}""");
            return p;
        }
        string here = Project("here"), there = Project("there");
        void Write(string project, string v)
        {
            Directory.CreateDirectory(Path.Combine(project, ".linkdemo_data"));
            Link.WinSqlite.Exec(Path.Combine(project, ".linkdemo_data", "d.db"), $"CREATE TABLE IF NOT EXISTS t(v); DELETE FROM t; INSERT INTO t VALUES('{v}');");
        }
        string? Read() => Link.WinSqlite.Scalar(Path.Combine(here, ".linkdemo_data", "d.db"), "SELECT v FROM t");
        using var other = new Link.LinkNode(Path.Combine(there, "local"), "test", () => Task.FromResult<IReadOnlyList<Link.LinkModule>>([new("linkdemo", "Link demo", there, false)]));
        other.Update(s => { s.Enabled = true; s.PcName = "OLD-LAPTOP"; });
        other.Listen(System.Net.IPAddress.Loopback, 0);
        var node = Link.LinkService.Node;
        node.Update(s => s.Enabled = true);
        node.Listen(System.Net.IPAddress.Loopback, 0);
        await node.PairWith("127.0.0.1", other.ListenPort, other.NewCode());

        Write(there, "one");
        var m = Modules.ModuleManifest.Load(here);
        var entry = new ModuleEntry { Id = m.Id, Name = m.Name, Folder = m.ModuleFolder, ApprovedHash = m.Hash };
        ConfigService.Current.Modules.Add(entry);
        Modules.ModuleManager.Reload();
        var first = await Link.LinkService.Resolve(node.Peers[0], "linkdemo", Link.LinkChoice.TakeTheirs, w);
        Check(first.Kind == Link.LinkOutcomeKind.Received && Read() == "one", "first sync applied from Orpheus");
        Write(there, "two");
        var host = Modules.ModuleManager.Find("linkdemo")!;
        w.Navigate("module:linkdemo");
        for (int i = 0; i < 100 && host.State is not Modules.ModuleState.Failed; i++) await Task.Delay(100);
        await Task.Delay(500);
        Check(Read() == "two", "opening the module's page fetched the newer data first");
        Check(Link.LinkService.Status("linkdemo")?.Kind == Link.LinkOutcomeKind.Received, "status: " + Link.LinkService.Describe(Link.LinkService.Status("linkdemo")!).Text);
        Render(w, Path.Combine(dir, "Link-module.png"));
        other.StopListening();
        await Task.Delay(200);
        await Modules.ModuleManager.StartAsync(host, w);
        await Task.Delay(300);
        Check(Link.LinkService.Status("linkdemo")?.Kind == Link.LinkOutcomeKind.Offline && Read() == "two", "status: " + Link.LinkService.Describe(Link.LinkService.Status("linkdemo")!).Text);
        Render(w, Path.Combine(dir, "Link-module-offline.png"));
        File.WriteAllText(Path.Combine(dir, "link.txt"), log.ToString());

        node.StopListening();
        node.Update(s => { s.Enabled = false; s.Peers.Clear(); s.Log.Clear(); });
        w.Navigate("Dashboard");
        Modules.ModuleManager.Remove(entry);
    }

    /// <summary>One element on its own, over the theme background colour.</summary>
    static void RenderElement(FrameworkElement el, string file)
    {
        var dpi = VisualTreeHelper.GetDpi(el);
        int pw = (int)(el.ActualWidth * dpi.DpiScaleX), ph = (int)(el.ActualHeight * dpi.DpiScaleY);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle((Brush)Application.Current.FindResource("BgBrush"), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            dc.DrawRectangle(new VisualBrush(el), null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        }
        var rtb = new RenderTargetBitmap(pw, ph, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    internal static void Render(Window w, string file)
    {
        // Render the window's template root so content margins are included.
        if (VisualTreeHelper.GetChildrenCount(w) == 0 || VisualTreeHelper.GetChild(w, 0) is not FrameworkElement el) return;
        el.UpdateLayout();
        var rtb = new RenderTargetBitmap((int)Math.Ceiling(el.ActualWidth), (int)Math.Ceiling(el.ActualHeight),
            96, 96, PixelFormats.Pbgra32);
        var bg = new DrawingVisual();
        using (var ctx = bg.RenderOpen())
            ctx.DrawRectangle(w.Background, null, new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        rtb.Render(bg);
        rtb.Render(el);
        SavePng(rtb, file);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    static void SavePng(BitmapSource src, string file)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using var fs = File.Create(file);
        enc.Save(fs);
    }

    static string Safe(string s) => string.Concat(s.Where(char.IsLetterOrDigit));
}
#endif
