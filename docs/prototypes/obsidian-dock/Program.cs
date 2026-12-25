using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;

// host.exe <child|owned|follow> <electron.exe> <electron app dir> <log>
static class P
{
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)] struct INPUT { public int type; public MOUSEINPUT mi; }
    [StructLayout(LayoutKind.Sequential)] struct MOUSEINPUT { public int dx, dy, data; public uint flags; public uint time; public IntPtr extra; }
    [DllImport("user32")] static extern IntPtr SetParent(IntPtr c, IntPtr p);
    [DllImport("user32", SetLastError = true)] static extern IntPtr GetWindowLongPtrW(IntPtr h, int i);
    [DllImport("user32", SetLastError = true)] static extern IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint f);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr h, uint f);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("user32")] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    static string _log = "", _mode = "";
    static IntPtr _host, _el;
    static readonly object G = new();
    static void Say(object o) { lock (G) File.AppendAllText(_log + ".host", $"{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()} {JsonSerializer.Serialize(o)}\n"); }

    static IntPtr FindElectron(int pid)
    {
        IntPtr found = 0;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var p);
            var s = new StringBuilder(200); GetWindowTextW(h, s, 200);
            if (p == pid && IsWindowVisible(h) && s.ToString() == "Scratch vault") { found = h; return false; }
            return true;
        }, 0);
        return found;
    }

    static RECT Area(FrameworkElement a)
    {
        var p = a.PointToScreen(new Point(0, 0)); var q = a.PointToScreen(new Point(a.ActualWidth, a.ActualHeight));
        return new RECT { L = (int)Math.Round(p.X), T = (int)Math.Round(p.Y), R = (int)Math.Round(q.X), B = (int)Math.Round(q.Y) };
    }
    static void Place(FrameworkElement a)
    {
        var r = Area(a);
        int x = r.L, y = r.T;
        if (_mode == "child") { var o = ((HwndSource)PresentationSource.FromVisual(a)).RootVisual.PointToScreen(new Point(0, 0)); x -= (int)Math.Round(o.X); y -= (int)Math.Round(o.Y); }
        SetWindowPos(_el, 0, x, y, r.R - r.L, r.B - r.T, 0x0040 | 0x0010); // show, no activate
    }
    static bool Fits(FrameworkElement a) { var r = Area(a); GetWindowRect(_el, out var e); return Math.Abs(r.L - e.L) + Math.Abs(r.T - e.T) + Math.Abs(r.R - e.R) + Math.Abs(r.B - e.B) <= 4; }

    // Only ever sends input when one of the two test windows is in front (and under the pointer).
    static bool Ours(IntPtr h) { var root = GetAncestor(h, 2); return root == _host || root == _el; }
    static bool Click(int x, int y)
    {
        if (!Ours(WindowFromPoint(new POINT { X = x, Y = y }))) return false;
        SetCursorPos(x, y);
        INPUT M(uint f) => new() { type = 0, mi = new MOUSEINPUT { flags = f } };
        SendInput(2, [M(2), M(4)], Marshal.SizeOf<INPUT>());
        return true;
    }
    static bool Type(char c)
    {
        if (!Ours(GetForegroundWindow())) return false;
        INPUT K(uint f) => new() { type = 1, mi = new MOUSEINPUT { dx = (c << 16), dy = (int)(4 | f) } }; // KEYEVENTF_UNICODE
        SendInput(2, [K(0), K(2)], Marshal.SizeOf<INPUT>());
        return true;
    }

    [STAThread]
    static void Main(string[] a)
    {
        _mode = a[0]; _log = a[3];
        var box = new TextBox { Height = 40, VerticalAlignment = VerticalAlignment.Top };
        var area = new Border { Background = System.Windows.Media.Brushes.DimGray };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(200) }); grid.ColumnDefinitions.Add(new());
        Grid.SetColumn(area, 1); grid.Children.Add(box); grid.Children.Add(area);
        var win = new Window { Title = "Dock test host", Width = 1000, Height = 700, Left = 80, Top = 60, Content = grid };
        win.Loaded += async (_, _) =>
        {
            try { await Run(win, box, area, a); } catch (Exception ex) { Say(new { error = ex.ToString() }); }
            Process.GetCurrentProcess().Kill(); // a crash, not a tidy exit
        };
        new Application().Run(win);
    }

    static async Task Run(Window win, TextBox box, Border area, string[] a)
    {
        _host = new WindowInteropHelper(win).Handle;
        var psi = new ProcessStartInfo(a[1]) { WorkingDirectory = a[2], UseShellExecute = false };
        psi.ArgumentList.Add(a[2]);
        psi.Environment["DOCK_LOG"] = _log; psi.Environment["DOCK_HOST"] = Environment.ProcessId.ToString();
        var sw = Stopwatch.StartNew();
        var el = Process.Start(psi)!;
        while (_el == 0 && sw.ElapsedMilliseconds < 12000) { _el = FindElectron(el.Id); await Task.Delay(30); }
        Say(new { step = "found", ms = sw.ElapsedMilliseconds, ok = _el != 0, dpiHost = GetDpiForWindow(_host), dpiEl = GetDpiForWindow(_el) });
        if (_el == 0) return;
        await Task.Delay(700);
        if (_mode == "child")
        {
            long st = (long)GetWindowLongPtrW(_el, -16);
            SetWindowLongPtrW(_el, -16, (IntPtr)((st & ~0x80000000L) | 0x40000000L));
            var r = SetParent(_el, _host);
            Say(new { step = "setparent", ok = r != 0, err = Marshal.GetLastWin32Error() });
        }
        else if (_mode == "owned") { SetWindowLongPtrW(_el, -8, _host); Say(new { step = "owner", err = Marshal.GetLastWin32Error() }); }
        void Follow(object? s, EventArgs e) => Place(area);
        win.LocationChanged += Follow; area.SizeChanged += (_, _) => Place(area);
        Place(area);
        await Task.Delay(400);
        Say(new { step = "placed", fits = Fits(area) });

        int good = 0;
        for (int i = 0; i < 5; i++) { win.Width += 30; win.Height -= 15; win.Left += 12; await Task.Delay(150); if (Fits(area)) good++; }
        Say(new { step = "move+resize", fits = good, of = 5 });

        win.Activate();
        var ar = Area(area); int cx = (ar.L + ar.R) / 2, cy = (ar.T + ar.B) / 2;
        if (_mode == "follow") SetWindowPos(_el, 0, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        await Task.Delay(300);
        bool clicked = Click(cx, cy); await Task.Delay(400);
        bool typed = Type('a'); await Task.Delay(60); Type('b'); await Task.Delay(400);
        var fg = GetForegroundWindow();
        Say(new { step = "type-in-electron", clicked, typed, foreground = fg == _host ? "host" : fg == _el ? "electron" : "other" });

        var bp = box.PointToScreen(new Point(30, 15));
        clicked = Click((int)bp.X, (int)bp.Y); await Task.Delay(400);
        typed = Type('x'); await Task.Delay(400);
        Say(new { step = "type-in-host", clicked, typed, hostText = box.Text, electronOnTopOfHost = Ours(WindowFromPoint(new POINT { X = cx, Y = cy })) && GetAncestor(WindowFromPoint(new POINT { X = cx, Y = cy }), 2) == (_mode == "child" ? _host : _el) && Fits(area) });

        // Does the embedded app stall when the host is busy?
        Click(cx, cy); await Task.Delay(400);
        var bg = Task.Run(async () => { await Task.Delay(500); Say(new { step = "key-while-host-busy", sent = Type('q') }); });
        Say(new { step = "busy-start" });
        Thread.Sleep(3000);
        Say(new { step = "busy-end" });
        await bg; await Task.Delay(500);
        Say(new { step = "killing-host" });
    }
}
