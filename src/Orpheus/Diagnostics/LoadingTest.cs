#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;
using Orpheus.Controls;
using Orpheus.Helpers;
using Orpheus.Models;
using Orpheus.Modules;
using Orpheus.Services;

namespace Orpheus.Diagnostics;

public static partial class DevTools
{
    /// <summary>
    /// --capture &lt;dir&gt; --part loading: a made-up module whose page is slow, has a slow picture, answers with an error, isn't
    /// there or never answers, then the dashboard's panels with nothing to show yet. In a dark and a light theme
    /// (loading.txt, Loading-*.png, Ghosts-*.png). The module's page is served from inside this program.
    /// </summary>
    static async Task LoadingTest(MainWindow w, string dir)
    {
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add($"{(ok ? "pass" : "FAIL")}  {what}");
        var original = ConfigService.Current.Theme.Clone();
        using var server = new SlowPage();
        try
        {
            log.Add($"Windows animation effects are {(SystemParameters.ClientAreaAnimation ? "on" : "off")}");
            var folder = Path.Combine(dir, "slow-module");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, ModuleManifest.FileName), """{"manifestVersion":1,"id":"slowpoke","name":"Slowpoke","backend":{"kind":"exe","command":["x.exe"]},"ui":{"iframe":{"path":"/#token={token}"}}}""");
            var m = ModuleManifest.Load(folder);
            if (ModuleManager.Find(m.Id) == null)
                ConfigService.Current.Modules.Add(new ModuleEntry { Id = m.Id, Name = m.Name, Icon = m.Icon, Folder = folder, ApprovedHash = m.Hash });
            ModuleManager.Reload(); // so the sidebar has it, on a fresh data folder too
            var host = ModuleManager.Find(m.Id)!;

            foreach (var theme in new[] { "Graphite", "Paper" })
            {
                ConfigService.Current.Theme.CopyColorsFrom(ThemePresets.Find(theme)!);
                ThemeService.Apply(ConfigService.Current.Theme);
                async Task Shot(string name) { await Task.Delay(120); CaptureScreen(w, Path.Combine(dir, $"Loading-{name}-{theme}.png")); } // drawn first
                log.Add("== " + theme);

                host.PretendForTest(m, ModuleState.Starting, server.Port, "Waiting for the backend to answer (12 of 60 s).\nLast check: nothing is accepting connections on port 1234 yet.");
                w.Navigate("module:" + m.Id);
                await Task.Delay(700);
                var view = FindAll<Views.Pages.ModuleView>(w).First();
                var cover = FindAll<LoadingCover>(view).First();
                async Task<bool> Until(Func<bool> done, int ms = 8000)
                {
                    for (var t = Stopwatch.StartNew(); t.ElapsedMilliseconds < ms; await Task.Delay(15)) if (done()) return true;
                    return done();
                }
                bool PageShown() => FindAll<WebView2>(view).FirstOrDefault() is { IsVisible: true };
                await Task.Delay(700);
                Check(cover.IsBusy && cover.Title == "Starting Slowpoke…" && FindAll<BusyRing>(cover).Single().IsMoving == Motion.Enabled, "starting: a ring, and the step it's on");
                await Shot("starting");

                // Slow to answer: the cover stays, and there's never a moment with neither cover nor page.
                (server.Delay, server.Status, server.Answered) = (2500, 200, 0);
                cover.CountAfter = TimeSpan.FromSeconds(1);
                host.PretendForTest(m, ModuleState.Running, server.Port);
                int gaps = 0, early = 0;
                bool shot = false;
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 15000 && !PageShown())
                {
                    if (cover.Visibility != Visibility.Visible) gaps++;
                    if (!cover.IsBusy && server.Answered == 0) early++;
                    if (!shot && cover.Waited.Length > 0) { shot = true; await Shot("slow"); }
                    await Task.Delay(10);
                }
                Check(PageShown() && server.Answered > 0 && gaps == 0 && early == 0 && shot, $"a slow page: the cover stays until it has loaded ({clock.ElapsedMilliseconds} ms, {gaps} moments with neither, {early} lifted early)");
                clock.Restart();
                bool drawn;
                while (!(drawn = PageDrawn(w, view)) && clock.ElapsedMilliseconds < 3000) await Task.Delay(5);
                Check(drawn, $"the page is drawn {clock.ElapsedMilliseconds} ms after the cover went");
                await Shot("opened");
                Check(cover.Visibility == Visibility.Collapsed && cover.Opacity == 1, "the cover is gone");
                cover.CountAfter = TimeSpan.FromSeconds(10);

                // A quick reload keeps the page up.
                server.Delay = 0;
                view.TestReload();
                int hidden = 0;
                for (int i = 0; i < 40; i++) { if (!PageShown()) hidden++; await Task.Delay(15); }
                Check(hidden == 0 && !cover.IsUp && server.Answered == 2, $"a quick reload really loads it again, and never hides the page ({hidden} of 40)");

                // The page is there, but a picture on it is slow.
                server.PictureDelay = 6000;
                clock.Restart();
                host.PretendForTest(m, ModuleState.Running, server.Port);
                await Task.Delay(400);
                Check(await Until(() => !cover.IsUp && PageShown()) && clock.ElapsedMilliseconds < 4000, $"a slow picture doesn't hold the page back ({clock.ElapsedMilliseconds} ms)");
                server.PictureDelay = 0;
                await Task.Delay(300);

                // Failures, each with a way to try again.
                async Task Fails(string what, string says)
                {
                    await Task.Delay(100); // the page hears of the change a moment later
                    bool ok = await Until(() => cover is { IsUp: true, IsBusy: false });
                    Check(ok && !PageShown() && cover.Title == "Slowpoke didn't open" && cover.Detail.Contains(says) && cover.Buttons.Any(b => (string)b.Content == "Try again"), $"{what}: \"{cover.Title}. {cover.Detail}\"");
                }
                server.Status = 500;
                host.PretendForTest(m, ModuleState.Running, server.Port);
                await Fails("an error from the module", "500");
                server.Status = 200;
                cover.Buttons.First().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Check(cover.IsBusy, "Try again says it's opening straight away");
                Check(await Until(PageShown), "and opens it once it works");

                host.PretendForTest(m, ModuleState.Running, SlowPage.ClosedPort());
                await Fails("nobody there", "reached");
                await Shot("failed");

                cover.Patience = TimeSpan.FromSeconds(1.5);
                server.Delay = 4000;
                host.PretendForTest(m, ModuleState.Running, server.Port);
                await Fails("never answers", "in time");

                // Stopped while it was still opening: the late failure mustn't replace what it says.
                host.PretendForTest(m, ModuleState.Running, server.Port);
                await Task.Delay(400);
                host.PretendForTest(m, ModuleState.Stopped, server.Port);
                await Task.Delay(2000);
                Check(cover is { IsUp: true, Title: "Slowpoke is stopped" } && !PageShown(), "stopping it while it opens says it's stopped");
                cover.Patience = TimeSpan.FromSeconds(30);
                server.Delay = 0;

                await GhostTest(w, dir, theme, Check);
            }

            // With animation effects off the ring is still and the cover goes at once.
            Motion.Override = false;
            var still = new LoadingCover();
            var win = new Window { Owner = w, Width = 500, Height = 260, Content = still, Style = (Style)Application.Current.FindResource("HubWindow") };
            win.Show();
            still.Say("Stopped", "");
            still.Busy("Starting Slowpoke…", "The first start can take a little while.");
            await Task.Delay(300);
            Check(!FindAll<BusyRing>(still).Single().IsMoving, "animation effects off: the ring is still");
            Render(win, Path.Combine(dir, "Loading-still.png"));
            still.Lift();
            Check(still.Visibility == Visibility.Collapsed, "and there's no fade");
            win.Close();
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        finally
        {
            Motion.Override = null;
            ConfigService.Current.Theme = original;
            ThemeService.Apply(original);
            File.WriteAllLines(Path.Combine(dir, "loading.txt"), log);
        }
    }

    /// <summary>The dashboard's placeholders: not for the first moment, then in the panels' shapes, then saying what they wait for.</summary>
    static async Task GhostTest(MainWindow w, string dir, string theme, Action<bool, string> Check)
    {
        w.Navigate("Dashboard");
        var v = FindAll<Views.Pages.DashView>(w).First();
        for (int i = 0; i < 100 && !v.TestReady; i++) await Task.Delay(100);
        await Task.Delay(1500);
        // Nothing fetched, every module "running", and no more news from Orpheus, so every panel is waiting.
        await v.TestScript("""
            window.__on = onMessage; onMessage = () => {}; window.__src = { ...src }; window.__mods = loc.modules;
            for (const o of [src, since]) for (const k of Object.keys(o)) delete o[k];
            loc.modules = ['finigan', 'momentum', 'dealer', 'nightshift', 'guardian'].map((id) => ({ id, name: id, state: 'running', word: 'running' }));
            for (const q of Object.values(loc.setup.panels)) if (q.type === 'weather') { q.place = 'London'; q.src = ['weather']; }
            place(); draw(); 0
            """);
        const string ghosts = "[...document.querySelectorAll('#dashboard .card:not([hidden]) .ghost')]";
        const string opacity = ghosts + ".map((g) => +getComputedStyle(g).opacity).join()";
        var first = (await v.TestScript(opacity)).Trim('"').Split(',');
        await Task.Delay(900);
        var later = (await v.TestScript(opacity)).Trim('"').Split(',');
        Check(first.All(x => x == "0") && later.Length >= 5 && later.All(x => x == "1"), $"placeholders wait before they show: {string.Join(' ', first)} then {string.Join(' ', later)}");
        Check(await v.TestScript(ghosts + ".every((g) => g.closest('.card').getAttribute('aria-busy') === 'true')") == "true", "their panels are aria-busy");
        Check(await v.TestScript(ghosts + ".every((g) => g.scrollHeight <= g.clientHeight + 1)") == "true", "nothing in them is cut off");
        Check(await v.TestScript("document.getAnimations().filter((a) => a.effect.target?.closest('.ghost') && a.playState === 'running').length") == "0", "and nothing in them keeps moving");
        CaptureScreen(w, Path.Combine(dir, $"Ghosts-{theme}.png"));
        await v.TestScript("document.querySelectorAll('[data-since]').forEach((p) => { p.dataset.since -= 14000; }); waits(); 0");
        Check((await v.TestScript(ghosts + "[0].querySelector('p').textContent")).Contains("seconds so far"), "after ten seconds they say what they're waiting for: " + await v.TestScript(ghosts + ".map((g) => g.querySelector('p').textContent).join(' / ')"));
        await Task.Delay(200);
        CaptureScreen(w, Path.Combine(dir, $"Ghosts-long-{theme}.png"));
        await v.TestScript("src.money = { data: null, error: 'Couldn’t reach it just now.' }; render('money'); 0");
        Check(await v.TestScript("cards.money.getAttribute('aria-busy') + cards.money.querySelector('.none button')?.textContent") == "\"falseTry again\"", "a failure isn't busy and offers Try again");
        await v.TestScript("cards.money.querySelector('.none button').click(); draw(); 0");
        Check(await v.TestScript("cards.money.getAttribute('aria-busy')") == "\"true\"", "which shows it loading again");
        await v.TestScript("onMessage = window.__on; for (const k of Object.keys(src)) delete src[k]; Object.assign(src, window.__src); loc.modules = window.__mods; place(); draw(); 0");
        v.Reload();
        await Task.Delay(500);
    }

    /// <summary>The made-up page is one flat colour, so it's drawn once the middle of the view has it.</summary>
    static bool PageDrawn(Window w, FrameworkElement view)
    {
        var at = view.PointToScreen(new Point(view.ActualWidth / 2, view.ActualHeight * 0.7));
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        GetWindowRect(hwnd, out var r);
        var screen = GetDC(IntPtr.Zero);
        var mem = CreateCompatibleDC(screen);
        var bmp = CreateCompatibleBitmap(screen, r.Right - r.Left, r.Bottom - r.Top);
        var old = SelectObject(mem, bmp);
        PrintWindow(hwnd, mem, 2 /* PW_RENDERFULLCONTENT */);
        uint c = GetPixel(mem, (int)at.X - r.Left, (int)at.Y - r.Top);
        SelectObject(mem, old);
        DeleteObject(bmp);
        DeleteDC(mem);
        ReleaseDC(IntPtr.Zero, screen);
        return c == 0x336699; // #996633, blue first
    }

    [System.Runtime.InteropServices.DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);

    /// <summary>A tiny web server on this PC that answers late, badly or not at all.</summary>
    sealed class SlowPage : IDisposable
    {
        readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        public volatile int Delay, PictureDelay, Status = 200, Answered;
        public int Port { get; }

        public SlowPage()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                try { while (true) { var c = await _listener.AcceptTcpClientAsync(); _ = Task.Run(() => Answer(c)); } }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException) { }
            });
        }

        async Task Answer(TcpClient client)
        {
            try
            {
                using var _ = client;
                using var s = client.GetStream();
                using var reader = new StreamReader(s, Encoding.ASCII, leaveOpen: true);
                var first = await reader.ReadLineAsync();
                if (string.IsNullOrEmpty(first)) return; // the browser opens spare connections
                while (await reader.ReadLineAsync() is { Length: > 0 }) { }
                bool page = first.StartsWith("GET / ");
                await Task.Delay(page ? Delay : first.Contains("/slow.png") ? PictureDelay : 0);
                int status = page ? Status : 404;
                var body = page && status == 200 ? "<!doctype html><title>Slowpoke</title><body style='margin:0;height:100vh;background:#996633;color:#fff;font:20px sans-serif'><p>Slowpoke is here</p><img src='/slow.png' alt=''>" : page ? "Internal Server Error" : "";
                await s.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 {status} X\r\nContent-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
                if (page) Interlocked.Increment(ref Answered);
            }
            catch (Exception ex) when (ex is IOException or SocketException) { } // it gave up waiting
        }

        /// <summary>A port nothing is listening on.</summary>
        public static int ClosedPort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int p = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return p;
        }

        public void Dispose() => _listener.Stop();
    }
}
#endif
