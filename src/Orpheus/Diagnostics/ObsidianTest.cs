#if DEBUG
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Orpheus.Services;
using Orpheus.Services.Notes;
using Orpheus.Views.Pages;

namespace Orpheus.Diagnostics;

/// <summary>
/// The Notes page with the real Obsidian, on a made-up vault: ORPHEUS_TEST_OBSIDIAN=&lt;vault&gt; and
/// ORPHEUS_OBSIDIAN_PROFILE=&lt;scratch profile&gt; with --capture. "ask" as ORPHEUS_TEST_OBSIDIAN_STEP stops at the first-time page.
/// </summary>
static class ObsidianTest
{
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out DockedWindowRect r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint f);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [StructLayout(LayoutKind.Sequential)] struct DockedWindowRect { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public int type; public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy, data; public uint flags; public uint time; public IntPtr extra; }

    static string Title(IntPtr h) { var s = new StringBuilder(500); GetWindowTextW(h, s, 500); return s.ToString(); }

    public static async Task Run(MainWindow w, string dir, string vault)
    {
        var log = new StringBuilder();
        int bad = 0;
        void Say(string what, bool ok, string more = "") { if (!ok) bad++; log.AppendLine($"{(ok ? "ok  " : "FAIL")} {what} {more}"); File.WriteAllText(Path.Combine(dir, "obsidian.txt"), log.ToString()); }
        async Task<bool> Until(Func<bool> f, int ms = 4000) { var t = Stopwatch.StartNew(); while (!f() && t.ElapsedMilliseconds < ms) await Task.Delay(40); return f(); }
        ConfigService.Current.Notes.Folder = vault;
        ConfigService.Current.Notes.ObsidianVault = "";
        ConfigService.Current.Notes.Obsidian = true;
        NotesStore.Restart();
        w.Activate();
        var time = Stopwatch.StartNew();
        w.Navigate("notes:Kyoto trip.md");
        await Task.Delay(400);
        var v = DevTools.FindAll<ObsidianView>(w).First();
        if (Environment.GetEnvironmentVariable("ORPHEUS_TEST_OBSIDIAN_STEP") == "ask")
        {
            await Task.Delay(800);
            DevTools.CaptureScreen(w, Path.Combine(dir, "Obsidian-first.png"));
            return;
        }
        Say("opens and docks", await Until(() => v.InPlace, 25000), time.ElapsedMilliseconds + " ms");
        var h = v.Docked;
        if (h == 0) return;
        Say("shows the note asked for", await Until(() => Title(h).StartsWith("Kyoto trip"), 8000), Title(h));
        await Task.Delay(2500);
        Screen(w, Path.Combine(dir, "Obsidian-docked.png"));

        int good = 0;
        for (int i = 0; i < 5; i++) { w.Width += 24; w.Height -= 12; w.Left += 10; if (await Until(() => v.InPlace, 700)) good++; }
        Say("follows moves and resizes", good == 5, good + " of 5");
        w.WindowState = WindowState.Maximized;
        Say("follows maximise", await Until(() => v.InPlace));
        w.WindowState = WindowState.Normal;
        Say("follows restore", await Until(() => v.InPlace));
        w.WindowState = WindowState.Minimized;
        Say("hides when Orpheus is minimised", await Until(() => !IsWindowVisible(h)));
        w.WindowState = WindowState.Normal;
        Say("comes back with it", await Until(() => v.InPlace));
        w.Navigate("Settings:Notes");
        Say("hides on another page", await Until(() => !IsWindowVisible(h)));
        await Task.Delay(700);
        Say("stays hidden there", !IsWindowVisible(h) && v.Docked == h);
        w.Navigate("Notes");
        Say("same window back on Notes", await Until(() => v.InPlace) && v.Docked == h);
        ShowWindowAsync(h, 6);
        await Task.Delay(300);
        Say("its own minimise is undone", await Until(() => v.InPlace));
        ShowWindowAsync(h, 3);
        await Task.Delay(300);
        Say("its own maximise is undone", await Until(() => v.InPlace));
        SetWindowPos(h, 0, 40, 40, 700, 500, 0x14);
        await Task.Delay(100);
        Say("goes back after being moved", await Until(() => v.InPlace));

        // Orpheus's own menus and dialogs must be in front of it.
        w.Activate();
        GetWindowRect(h, out var r);
        int cx = (r.L + r.R) / 2, cy = (r.T + r.B) / 2;
        IntPtr At() => GetAncestor(WindowFromPoint(new POINT { X = cx, Y = cy }), 2);
        Say("in front of Orpheus's page", At() == h);
        var pop = new Popup { Placement = PlacementMode.AbsolutePoint, PlacementTarget = w, Child = new Border { Width = 200, Height = 120, Background = System.Windows.Media.Brushes.Teal } };
        var p = v.PointToScreen(new Point(v.ActualWidth / 2 - 100, v.ActualHeight / 2 - 60));
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(w);
        pop.HorizontalOffset = p.X / dpi.DpiScaleX; pop.VerticalOffset = p.Y / dpi.DpiScaleY;
        pop.IsOpen = true;
        await Task.Delay(600);
        Say("a menu shows in front of it", At() == GetAncestor(((HwndSource)PresentationSource.FromVisual(pop.Child)).Handle, 2));
        pop.IsOpen = false;
        var dialog = new Window { Owner = w, Width = 400, Height = 250, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowActivated = true, Title = "Dialog" };
        dialog.Show();
        await Task.Delay(900);
        GetWindowRect(new WindowInteropHelper(dialog).Handle, out var dr);
        Say("a dialog stays in front of it", GetAncestor(WindowFromPoint(new POINT { X = (dr.L + dr.R) / 2, Y = (dr.T + dr.B) / 2 }), 2) == new WindowInteropHelper(dialog).Handle);
        dialog.Close();

        // Real typing, only while the docked window is under the pointer and in front.
        w.Activate();
        await Task.Delay(400);
        if (At() == h)
        {
            SetCursorPos(cx, cy);
            SendInput(2, [M(2), M(4)], Marshal.SizeOf<INPUT>());
            await Task.Delay(700);
            bool ours = GetForegroundWindow() == h;
            foreach (var c in "zq") if (GetForegroundWindow() == h) { SendInput(2, [K(c, 0), K(c, 2)], Marshal.SizeOf<INPUT>()); await Task.Delay(80); }
            var file = Path.Combine(vault, "Kyoto trip.md");
            Say("typing reaches the note", ours && await Until(() => File.ReadAllText(file).Contains("zq"), 6000), ours ? "" : "(it didn't get the focus)");
            Say("Orpheus sees the change", NotesStore.Read("Kyoto trip.md").Item1.Body.Contains("zq"));
        }
        w.Navigate("notes:Packing.md");
        Say("opens another note in it", await Until(() => Title(h).StartsWith("Packing"), 8000) && v.InPlace, Title(h));

        v.PopOut();
        await Task.Delay(700);
        Say("pops out as a window", IsWindowVisible(h) && v.Docked == 0);
        w.Navigate("Settings:Notes");
        await Task.Delay(500);
        Say("and stays when you leave Notes", IsWindowVisible(h));
        w.Navigate("Notes");
        Say("comes back on Notes", await Until(() => v.InPlace) && v.Docked == h);
        PostMessageW(h, 0x10, 0, 0);
        Say("closing Obsidian is noticed", await Until(() => !IsWindow(h) && v.Docked == 0, 8000));
        await Task.Delay(500);
        DevTools.CaptureScreen(w, Path.Combine(dir, "Obsidian-closed.png"));
        w.Navigate("Settings:Notes");
        w.Navigate("Notes");
        Say("and it opens again", await Until(() => v.InPlace, 25000));
        await Task.Delay(1500);
        log.AppendLine(bad == 0 ? "ALL PASSED" : bad + " FAILED");
        File.WriteAllText(Path.Combine(dir, "obsidian.txt"), log.ToString());
        w.Close(); // Obsidian should close with it: checked from outside
    }

    static INPUT M(uint f) => new() { type = 0, mi = new MOUSEINPUT { flags = f } };
    static INPUT K(char c, uint f) => new() { type = 1, mi = new MOUSEINPUT { dx = c << 16, dy = (int)(4 | f) } };

    /// <summary>The window as it is on screen, with what's docked over it.</summary>
    static void Screen(MainWindow w, string file) => DevTools.CaptureDesktop(w, file);
}
#endif
