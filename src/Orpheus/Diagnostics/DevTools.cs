#if DEBUG
using System.IO;
using System.Text;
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
///   Orpheus.exe --notestest &lt;dir&gt;  the notes folder shared with Obsidian, on temporary folders (NotesTest)
/// Add --data &lt;folder&gt; (or set ORPHEUS_DATA) to use a scratch folder and keep your real settings untouched.
/// </summary>
public static partial class DevTools
{
    /// <summary>The value after a command-line switch, e.g. "--part tools".</summary>
    static string? Arg(string flag)
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, flag);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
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

    /// <summary>What is on screen where the window is, including other windows held over it.</summary>
    public static void CaptureDesktop(Window w, string file)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        GetWindowRect(hwnd, out var r);
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, width, height);
        var old = SelectObject(mem, bmp);
        BitBlt(mem, 0, 0, width, height, screen, r.Left, r.Top, 0x00CC0020 /* SRCCOPY */);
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
            PullRequestTest(dir, Check);
            TuyaTest.Run(Log);
            var sealedKey = Widgets.LightsWidget.Protect("0123456789abcdef");
            Log($"Lights key storage: {(Widgets.LightsWidget.Unprotect(sealedKey) == "0123456789abcdef" && !sealedKey.Contains("0123") ? "pass" : "FAIL")}");
            LightsUnreadableKeyTest(Check);
            SettingsChecks(Path.Combine(dir, "settings"), Check, Log);
            var linkDir = Path.Combine(dir, "link");
            Task.Run(() => LinkTest.RunAsync(linkDir)).GetAwaiter().GetResult();
            foreach (var line in File.ReadAllLines(Path.Combine(linkDir, "linktest.txt"))) Log("Link " + line);
            Log("OK");
        }
        catch (Exception ex) { Log("FAILED: " + ex); }

        File.WriteAllText(Path.Combine(dir, "selftest.txt"), sb.ToString());
    }

    /// <summary>A light key that can't be decrypted stays stored exactly as it was, until a new key is entered.</summary>
    static void LightsUnreadableKeyTest(Action<bool, string> check)
    {
        var bytes = Convert.FromBase64String(Widgets.LightsWidget.Protect("0123456789abcdef"));
        bytes[^1] ^= 0xFF;
        var damaged = Convert.ToBase64String(bytes);
        var store = new WidgetConfig { Type = "lights" };
        store.Settings["lights"] = System.Text.Json.JsonSerializer.Serialize(new[]
        {
            new { Id = "damaged", Name = "Damaged", Key = damaged, Ip = "", Ver = 3.3 },
            new { Id = "good", Name = "Good", Key = Widgets.LightsWidget.Protect("fedcba9876543210"), Ip = "", Ver = 3.3 },
        });
        string Stored(int i)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(store.Settings["lights"]);
            return doc.RootElement[i].GetProperty("Key").GetString()!;
        }
        var lights = new Widgets.LightsWidget { Config = store };
        check(Widgets.LightsWidget.Unprotect(damaged) == null, "a damaged light key can't be read");
        lights.TestResave("good", "192.0.2.1");
        lights.TestResave("damaged", "192.0.2.2");
        check(Stored(0) == damaged && store.Settings["lights"].Contains("192.0.2.2"), "an unreadable light key is saved back unchanged");
        check(Widgets.LightsWidget.Unprotect(Stored(1)) == "fedcba9876543210", "a readable light key beside it is kept");
        lights.TestResave("damaged", "192.0.2.3", "damaged", "abcdefghij012345");
        check(Widgets.LightsWidget.Unprotect(Stored(0)) == "abcdefghij012345", "a new light key replaces the unreadable one");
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
        SamplePullRequests(); // never the real ones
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
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_OBSIDIAN") is { Length: > 0 } vault)
        {
            await Task.Delay(1500);
            try { await ObsidianTest.Run(w, dir, vault); } catch (Exception ex) { File.AppendAllText(Path.Combine(dir, "obsidian.txt"), "FAILED: " + ex); }
            Application.Current.Shutdown();
            return;
        }
        await Task.Delay(2500);
        w.Navigate("Apps"); // off to start with, so this goes to its switch in Settings
        await Task.Delay(900);
        Render(w, Path.Combine(dir, "Apps-off.png"));
        ConfigService.Current.ShowAppsPage = true;
        w.ShowAppsNav();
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

        // "controls" = every control style and its movement, "loading" = slow and failing pages and panels, "1" = panels and their menus, "looks" = every theme and font set, "sessions" = the Sessions tab and projects, "voice" = speaking, dictation and answers, "train" = voice training.
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_SHELL") == "1")
        {
            await CaptureShell(w, dir);
            Application.Current.Shutdown();
            return;
        }
        if ((Arg("--part") ?? Environment.GetEnvironmentVariable("ORPHEUS_TEST_DASH")) is { Length: > 0 } part)
        {
            if (part == "controls") await ControlsTest(w, dir); else if (part == "loading") await LoadingTest(w, dir); else if (part == "layouts") await LayoutTest.Run(w, dir); else if (part == "focal") await FocalTest(w, dir); else if (part == "voice") await VoiceTest(w, dir); else if (part == "sessions") await SessionsTest(w, dir); else if (part == "train") { w.Navigate("Dashboard"); await Task.Delay(6000); await TrainTest.Run(w, FindAll<Views.Pages.DashView>(w).First(), dir); } else if (part == "tools") await AgentTest.Tools(w, dir); else if (part == "agent") await AgentTest.Agent(w, dir); else await DashTest(w, dir, looks: part == "looks");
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
            await CapturePromptDialog(cv, dir);
            w.Navigate("Settings:Claude");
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
            foreach (var (section, name) in new[] { ("Modules", "HealthList"), ("Notifications", "PopupsBox"), ("Claude", "UsageGrid"), ("Data", "BackupStatus") })
            {
                w.Navigate("Settings:" + section);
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
            var strip = w.MaxButton.PointToScreen(new Point(-420, 16));
            var profile = w.ProfileButton.PointToScreen(new Point(14, 14));
            var page = w.MaxButton.PointToScreen(new Point(-300, 120));
            File.WriteAllText(Path.Combine(dir, "chrome.txt"),
                $"max button: {Hit(max)} (want 9)\ncaption strip: {Hit(strip)} (want 2)\nprofile button: {Hit(profile)} (want 1)\npage: {Hit(page)} (want 1)\n" +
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
        w.Navigate("Settings:Appearance");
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
            w.Navigate("Settings:Modules");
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
        if ((Arg("--notes") ?? Environment.GetEnvironmentVariable("ORPHEUS_TEST_NOTES")) is { Length: > 0 } notesFolder)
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
                // An Obsidian note (links and callouts) opens read-only and isn't rewritten; in a plain note only the typed line changes.
                const string vaultNote = "---\ntags:\n  - JapanTrip\n---\nSee [[Japan|the country]].\n\n![[photo.png]]\n\n> [!note] Title\n> Book early.\n";
                const string plainNote = "- one\n- two\n\n\nSecond paragraph.\n";
                var obsidianPath = Path.Combine(notesFolder, "Obsidian note.md");
                var plainPath = Path.Combine(notesFolder, "Plain list.md");
                File.WriteAllText(obsidianPath, vaultNote);
                File.WriteAllText(plainPath, plainNote);
                await Task.Delay(1500);
                w.Navigate("notes:Obsidian note.md");
                await Task.Delay(2500);
                await nv.TestTypeAsync("Should not appear.");
                await Task.Delay(2000);
                CaptureScreen(w, Path.Combine(dir, "Notes-readonly.png"));
                File.AppendAllText(Path.Combine(dir, "notes.txt"), "---- read-only note unchanged: " + (File.ReadAllText(obsidianPath) == vaultNote) + "\n");
                w.Navigate("notes:Plain list.md");
                await Task.Delay(2500);
                await nv.TestTypeAsync(" Added.");
                await Task.Delay(2500);
                var plain = File.ReadAllText(plainPath);
                File.AppendAllText(Path.Combine(dir, "notes.txt"), "---- only the typed line changed: " + (plain == plainNote.Replace("paragraph.", "paragraph. Added.")) + "\n" + plain);
            }
            CaptureScreen(w, Path.Combine(dir, "Notes-trip.png"));
            w.Navigate("Settings:Notes");
            await Task.Delay(800);
            if (FindAll<Views.Pages.SettingsView>(w).FirstOrDefault()?.FindName("NotesFolderText") is FrameworkElement nf)
            {
                nf.BringIntoView(new Rect(0, -80, 10, 400));
                await Task.Delay(500);
            }
            Render(w, Path.Combine(dir, "Settings-notes.png"));
        }

        Application.Current.Shutdown();
    }

    /// <summary>The "Save a prompt" dialog and its open drop-down, in the current scheme and in Paper (light).</summary>
    static async Task CapturePromptDialog(Views.Pages.ClaudeView cv, string dir)
    {
        var original = ConfigService.Current.Theme.Clone();
        // Enough made-up modules that the list has to scroll; taken out again afterwards.
        var samples = Enumerable.Range(1, 14).Select(i => new ModuleEntry { Id = $"sample{i}", Name = $"Sample_module {i}" }).ToList();
        ConfigService.Current.Modules.AddRange(samples);
        foreach (var light in new[] { false, true })
        {
            if (light)
            {
                ConfigService.Current.Theme.CopyColorsFrom(ThemePresets.Find("Paper")!);
                ThemeService.Apply(ConfigService.Current.Theme);
            }
            var suffix = light ? "-light" : "";
            var done = new TaskCompletionSource();
            // TestEditPrompt blocks while the dialog is open, so this runs inside the dialog's own message loop.
            _ = Application.Current.Dispatcher.InvokeAsync(async () =>
            {
                await Task.Delay(900);
                var dialog = Application.Current.Windows.OfType<Window>().First(x => x.Title == "Save a prompt");
                Render(dialog, Path.Combine(dir, $"Prompt{suffix}.png"));
                var pick = FindAll<Controls.ChoiceButton>(dialog).Single();
                pick.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Task.Delay(600);
                var menu = PresentationSource.CurrentSources.Cast<PresentationSource>()
                    .SelectMany(s => FindAll<System.Windows.Controls.ContextMenu>(s.RootVisual)).First(m => m.IsOpen);
                RenderElement(menu, Path.Combine(dir, $"Prompt-menu{suffix}.png"));
                menu.IsOpen = false;
                dialog.Close();
                done.SetResult();
            });
            cv.TestEditPrompt();
            await done.Task;
        }
        foreach (var s in samples) ConfigService.Current.Modules.Remove(s);
        ConfigService.Current.Theme = original;
        ThemeService.Apply(original);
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
