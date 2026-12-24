#if DEBUG
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orpheus.Controls;
using Orpheus.Models;
using Orpheus.Services;
using Orpheus.Views.Pages;

namespace Orpheus.Diagnostics;

// ORPHEUS_TEST_SHELL=1: the sidebar with more modules than fit, the top bar, the profile menu, the logo in each theme and every Settings section.
public static partial class DevTools
{
    /// <summary>A module's figures are kept when it runs, whatever page you're on, and still show once it has stopped or its source can't be reached.</summary>
    static async Task KeptFigures(MainWindow w, string dir, Action<bool, string> Check)
    {
        var folder = Path.Combine(dir, "fake-dealer");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "manifest.json"), """{"manifestVersion":1,"id":"dealer","name":"Dealer","backend":{"kind":"exe","command":["powershell.exe","-NoProfile","-ExecutionPolicy","Bypass","-File","serve.ps1","{port}"],"health":"/health"},"ui":{"iframe":{"path":"/#token={token}"}}}""");
        File.WriteAllText(Path.Combine(folder, "serve.ps1"), """
            $l = [Net.HttpListener]::new(); $l.Prefixes.Add("http://127.0.0.1:$($args[0])/"); $l.Start()
            while ($true) {
              $c = $l.GetContext()
              $b = [Text.Encoding]::UTF8.GetBytes('{"status":"ok","deals":[{"destination":"OSL","destination_name":"Oslo","price":34,"currency":"GBP","baseline":154,"grade":"great"},{"destination":"PMI","destination_name":"Palma de Mallorca","price":27,"currency":"GBP","baseline":113,"grade":"great"},{"destination":"XQZ","price":90,"currency":"GBP","baseline":120,"grade":"good"}]}')
              $c.Response.ContentType = 'application/json'; $c.Response.OutputStream.Write($b, 0, $b.Length); $c.Response.Close()
            }
            """);
        var entry = new ModuleEntry { Id = "dealer", Name = "Dealer", Icon = "\uE709", Folder = folder, ApprovedHash = Modules.ModuleManifest.Load(folder).Hash };
        ConfigService.Current.Modules.Add(entry);
        Modules.ModuleManager.Reload();
        var host = Modules.ModuleManager.Find("dealer")!;
        w.Navigate("Settings");
        await Task.Delay(300);
        await host.StartAsync(_ => false);
        await Task.Delay(2500);
        Check(host.State == Modules.ModuleState.Running && DashData.Cached("deals")?.AsArray().Count == 3, $"a module's figures are kept while you're on another page ({host.State} {host.Message})");
        host.Stop();
        w.Navigate("Dashboard");
        await Task.Delay(1800);
        var v = FindAll<DashView>(w).First();
        await v.TestScript("cards.fares.scrollIntoView({block:'center'})");
        await Task.Delay(500);
        var fares = await v.TestScript("cards.fares.textContent");
        Check(fares.Contains("Oslo") && fares.Contains("Palma de Mallorca") && fares.Contains("XQZ") && !fares.Contains("OSL") && fares.Contains("Start"), "stopped, the last deals still show, by place name: " + fares);
        await v.TestPicture(Path.Combine(dir, "Kept-deals.png"));
        DashData.SetForTest("m:^GSPC:1M", """{"price":7431,"from":7183,"currency":"USD","t":[1,2,3,4],"v":[7183,7300,7250,7431]}""", DateTime.Now.AddHours(-5));
        DashData.SetErrorForTest("m:^GSPC:1M", "Couldn't reach it just now.");
        await Task.Delay(600);
        await v.TestScript("cards.market.scrollIntoView({block:'center'})");
        await Task.Delay(400);
        var market = await v.TestScript("cards.market.querySelector('.kept')?.textContent+'|'+cards.market.textContent.includes('7,431')");
        Check(!market.Contains("undefined") && market.Contains("|true"), "offline, a market shows its last price and from when: " + market);
        await v.TestPicture(Path.Combine(dir, "Kept-market.png"));
        DashData.SetForTest("m:^GSPC:1M", """{"price":7431,"from":7183,"currency":"USD","t":[1,2,3,4],"v":[7183,7300,7250,7431]}""", DateTime.Now.AddDays(-30));
        DashData.ReopenForTest();
        Check(DashData.Cached("deals")?.AsArray().Count == 3 && DashData.Cached("m:^GSPC:1M") != null, "closed and opened again, even a month later, the last figures are still there");
        Check(w.BrandName.FontSize == w.Greeting.FontSize, "the greeting is the size of the name");
        ConfigService.Current.Modules.Remove(entry);
        Modules.ModuleManager.Reload();
    }

    static async Task CaptureShell(MainWindow w, string dir)
    {
        if (!ConfigService.IsScratch) return; // adds made-up modules
        var log = new List<string>();
        void Check(bool ok, string what) => log.Add((ok ? "pass: " : "FAIL: ") + what);
        try
        {
            var c = ConfigService.Current;
            string[] names = ["Covr", "Dealer", "Finigan", "Guardian", "The Informant", "Momentum", "Night Shift", "Privacy", "Questioner", "Quizzler", "Scholar"];
            string[] icons = ["\uE8A5", "\uE709", "\uE8C7", "\uEA18", "\uE721", "\uE9D9", "\uE708", "\uE72E", "\uE720", "\uE8FD", "\uE7BE"];
            var had = c.Modules.ToList();
            c.Modules.Clear();
            for (int i = 0; i < names.Length; i++) c.Modules.Add(new ModuleEntry { Id = "test" + i, Name = names[i], Icon = icons[i], Folder = Path.Combine(dir, "none" + i) });
            Modules.ModuleManager.Reload();
            double width = w.Width, height = w.Height;
            bool apps = c.ShowAppsPage;

            c.ShowAppsPage = false; w.ShowAppsNav();
            Check(w.RecentPanel.Children.Count == 0 && !w.RecentHeader.IsVisible && !w.NavApps.IsVisible && !w.SearchBox.IsVisible, "no Apps page: no Recent, no search");

            foreach (var icons1 in new[] { false, true })
            foreach (var h in new[] { 520.0, 700, 733, 1000 })
            {
                w.SetSidebar(icons1);
                w.Height = h;
                await Task.Delay(500);
                var sv = w.ModulesScroll;
                string at = $"{(icons1 ? "icons" : "names")} at {h:0}";
                // Every row that shows is wholly inside the scroller, wherever it's scrolled to, and nothing hangs out of the sidebar.
                bool Whole() => w.ModulesPanel.Children.Cast<FrameworkElement>().All(r =>
                {
                    double top = r.TranslatePoint(new Point(), sv).Y, end = top + 36;
                    return end <= 0.5 || top >= sv.ViewportHeight - 0.5 || (top >= -0.5 && end <= sv.ViewportHeight + 0.5);
                });
                Check(Whole(), $"{at}: no row is cut at the top");
                bool more = sv.ScrollableHeight > 1;
                Check(w.MoreBelow.IsVisible == more, $"{at}: the arrow shows only when there's more ({more})");
                Check(w.ModulesArea.TranslatePoint(new Point(0, w.ModulesArea.ActualHeight), w.Root).Y <= w.Root.ActualHeight - 10, $"{at}: it stays inside the window");
                foreach (var nav in new[] { w.NavDashboard, w.NavToday, w.NavNotes, w.NavClaude, w.NavLocalAi })
                    if (!nav.IsVisible || nav.TranslatePoint(new Point(), w.Root).Y < 40) Check(false, $"{at}: {nav.Tag} is in view");
                // The icon in the middle of its button, whole.
                var first = (FrameworkElement)w.ModulesPanel.Children[0];
                if (icons1)
                {
                    var glyph = FindAll<TextBlock>(first).First();
                    double left = glyph.TranslatePoint(new Point(), first).X, right = first.ActualWidth - left - glyph.ActualWidth;
                    Check(first.ActualWidth >= 40 && Math.Abs(left - right) < 1.5 && left >= 10, $"{at}: icons are whole and centred ({left:0.#} | {right:0.#} of {first.ActualWidth:0})");
                }
                Render(w, Path.Combine(dir, $"Shell-{(icons1 ? "icons" : "names")}-{h:0}.png"));
                if (!more) continue;
                sv.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });
                await Task.Delay(700);
                Check(sv.VerticalOffset > 1 && Whole(), $"{at}: a notch of the wheel moves by whole rows ({sv.VerticalOffset:0})");
                for (int i = 0; i < 12; i++) { w.MoreBelow.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); await Task.Delay(350); }
                Check(sv.VerticalOffset >= sv.ScrollableHeight - 1 && !w.MoreBelow.IsVisible && Whole(), $"{at}: the arrow goes to the end, then hides ({sv.VerticalOffset:0} of {sv.ScrollableHeight:0})");
                Render(w, Path.Combine(dir, $"Shell-{(icons1 ? "icons" : "names")}-{h:0}-end.png"));
                sv.ScrollToTop();
                await Task.Delay(100);
            }
            w.SetSidebar(false);
            w.Height = 560;
            await Task.Delay(300);
            w.Navigate("module:test9");
            await Task.Delay(900);
            var pick = w.ModulesPanel.Children.OfType<RadioButton>().First(r => r.IsChecked == true);
            double y = pick.TranslatePoint(new Point(), w.ModulesScroll).Y;
            Check(y >= -1 && y + 36 <= w.ModulesScroll.ViewportHeight + 1, "opening a module that's out of sight brings it into view");
            Check(w.DateText.IsVisible && w.TimeText.Text.Length == 5 && w.ProfileButton.IsVisible, $"the top bar is there on a module: {w.DateText.Text} {w.TimeText.Text}");
            Render(w, Path.Combine(dir, "Shell-module.png"));

            // Recent comes back with the Apps page.
            c.ShowAppsPage = true;
            var app = new AppEntry { Name = "Notepad", Path = @"C:\Windows\notepad.exe", LastLaunched = DateTime.Now };
            c.Apps.Add(app);
            w.Height = 1000;
            w.ShowAppsNav();
            await Task.Delay(400);
            Check(w.RecentPanel.Children.Count > 0 && w.RecentHeader.IsVisible, "with the Apps page on, Recent is back");
            Render(w, Path.Combine(dir, "Shell-recent.png"));
            c.Apps.Remove(app);
            c.ShowAppsPage = apps; w.ShowAppsNav();
            w.Width = width; w.Height = height;

            // The profile menu, as it opens.
            void Menu(string file)
            {
                var menu = w.ProfileMenu();
                menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                menu.Arrange(new Rect(menu.DesiredSize));
                menu.UpdateLayout();
                var rtb = new RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth * 2), (int)Math.Ceiling(menu.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
                rtb.Render(menu);
                SavePng(rtb, Path.Combine(dir, file));
            }
            w.Navigate("Dashboard");
            await Task.Delay(1500);
            // The logo, its name, the greeting, the date, the profile and the window buttons share one middle line.
            double Mid(FrameworkElement e) => e.TranslatePoint(new Point(0, e.ActualHeight / 2), w.Root).Y;
            var line = new FrameworkElement[] { w.Logo, w.BrandName, w.SidebarToggle, w.Greeting, w.DateText, w.TimeText, w.ProfileButton, w.MaxButton };
            Check(w.Greeting.IsVisible && line.All(e => Math.Abs(Mid(e) - Mid(w.Logo)) < 0.6), "the top line is level: " + string.Join(" ", line.Select(e => $"{Mid(e):0.#}")));
            foreach (var wide in new[] { 760.0, 855, 1040, 1060, 1280 })
            {
                w.Width = wide;
                await Task.Delay(400);
                w.Greeting.Measure(new Size(double.PositiveInfinity, 60));
                double needs = w.Greeting.DesiredSize.Width, has = (w.DateText.IsVisible ? w.DateText : w.TimeText).TranslatePoint(new Point(), w.TopBar).X;
                w.Greeting.InvalidateMeasure();
                Check(needs <= has + 1 && w.BrandName.TranslatePoint(new Point(w.BrandName.ActualWidth, 0), w.SidebarHead).X < w.SidebarToggle.TranslatePoint(new Point(), w.SidebarHead).X, $"{wide:0} wide: the greeting ({needs:0}) fits beside the date ({has:0})");
                await Task.Delay(100);
                Render(w, Path.Combine(dir, $"Shell-top-{wide:0}.png"));
            }
            w.Width = width;
            w.WindowState = WindowState.Maximized;
            w.MaxButton.Tag = "hover";
            await Task.Delay(700);
            Check(w.MaxIcon.Data == w.FindResource("RestoreIcon"), "maximised, the middle button is Restore");
            Render(w, Path.Combine(dir, "Shell-max.png"));
            w.MaxButton.Tag = null;
            w.WindowState = WindowState.Normal;
            await Task.Delay(500);
            w.ShowUpdates(3);
            Menu("Profile-dash.png");
            w.ProfileButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Task.Delay(900);
            CaptureScreen(w, Path.Combine(dir, "Profile-open.png"));
            Check(w.ProfileMenuForTest is { IsOpen: true } open && open.PointToScreen(new Point(open.ActualWidth, 0)) is var edge && Math.Abs(edge.X - w.ProfileButton.PointToScreen(new Point(w.ProfileButton.ActualWidth, 0)).X) < 12, "the menu opens under the button, inwards");
            if (w.ProfileMenuForTest is { } m1) m1.IsOpen = false;
            w.Navigate("Settings");
            Check(w.ProfileButton.Tag as string == "on" && !w.NavDashboard.IsChecked == true, "in Settings the profile button is lit and nothing in the sidebar is");
            Menu("Profile-settings.png");
            w.ShowUpdates(0);

            // Every section, wide and narrow. Made-up accounts, devices and versions: nothing about this PC is in the pictures.
            var s = w.SettingsPage;
            foreach (var key in new[] { "General", "Appearance", "Dashboard", "Voice", "Notifications", "Modules", "Claude", "LocalAi", "Notes", "Keys", "Devices", "Setup", "Data" })
            {
                w.Navigate("Settings:" + key);
                await Task.Delay(key is "Keys" or "Devices" ? 2500 : 500);
                if (key == "Keys") s.ShowAccounts([new("claude", "Claude", true, true, "Pro", "you@example.com"), new("github", "GitHub", true, false, "", ""), new("tailscale", "Tailscale", false, null, "", "")]);
                if (key == "Devices")
                {
                    s.ShowDevices([new("LAPTOP", "Windows", "100.64.0.1", true, null, true), new("iphone", "iPhone or iPad", "100.64.0.2", false, DateTime.UtcNow.AddHours(-3), false)]);
                    s.ShowPhones(null, JsonNode.Parse($$"""[{"id":1,"name":"iPhone","last_seen":{{DateTimeOffset.UtcNow.AddMinutes(-20).ToUnixTimeSeconds()}}}]""")!.AsArray());
                }
                await Task.Delay(200);
                Check(s.SectionShown == key, $"Settings:{key} opens its section");
                var card = FindAll<ScrollViewer>(s).First(x => x.Name == "SectionScroll");
                Check(card.ScrollableWidth < 1, $"{key}: nothing runs off the side");
                Render(w, Path.Combine(dir, $"Set-{key}.png"));
            }
            w.Navigate("Settings:Link");
            Check(s.SectionShown == "Devices", "Settings:Link opens Devices");
            w.Width = 760;
            await Task.Delay(500);
            w.Navigate("Settings:Keys");
            await Task.Delay(300);
            Check(FindAll<ChoiceButton>(s).Any(b => b.IsVisible && b.Value == "Keys"), "a narrow window has the sections in a drop-down");
            Render(w, Path.Combine(dir, "Set-narrow.png"));
            w.Width = width;

            await KeptFigures(w, dir, Check);

            // The logo in the colours of each theme.
            var before = c.Theme.Clone();
            var row = new WrapPanel { Width = 1200 };
            foreach (var p in ThemePresets.All)
            {
                c.Theme.CopyColorsFrom(p);
                ThemeService.Apply(c.Theme);
                var logo = new LaurelLogo { Width = 96, Height = 96 };
                var cell = new StackPanel { Width = 150, Background = ThemeService.Brush("BgBrush") };
                cell.Children.Add(logo);
                cell.Children.Add(new TextBlock { Text = p.Name, Foreground = ThemeService.Brush("TextBrush"), HorizontalAlignment = HorizontalAlignment.Center });
                cell.Measure(new Size(150, 130)); cell.Arrange(new Rect(0, 0, 150, 130)); cell.UpdateLayout();
                var shot = new RenderTargetBitmap(300, 260, 192, 192, PixelFormats.Pbgra32);
                shot.Render(cell);
                row.Children.Add(new Image { Source = shot, Width = 150, Height = 130 });
            }
            row.Measure(new Size(1200, 2000)); row.Arrange(new Rect(row.DesiredSize)); row.UpdateLayout();
            var all = new RenderTargetBitmap((int)row.ActualWidth, (int)row.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            all.Render(row);
            SavePng(all, Path.Combine(dir, "Logos.png"));
            c.Theme = before;
            ThemeService.Apply(before);
            c.Modules.Clear();
            c.Modules.AddRange(had);
            Modules.ModuleManager.Reload();
        }
        catch (Exception ex) { log.Add("FAILED: " + ex); }
        finally { File.WriteAllLines(Path.Combine(dir, "shell.txt"), log); }
    }
}
#endif
