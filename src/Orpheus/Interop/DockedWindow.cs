using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Orpheus.Interop;

/// <summary>
/// Another program's window, held over part of ours. Our window becomes its owner, which keeps it just above ours and
/// hides it when ours is minimised; it stays a separate, unmodified program, so neither can take the other down.
/// </summary>
internal sealed class DockedWindow
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hh, uint flags);
    [DllImport("user32.dll")] static extern IntPtr SetWindowLongPtrW(IntPtr h, int i, IntPtr v);
    [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, int m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);

    const int GWLP_HWNDPARENT = -8, SW_HIDE = 0, SW_SHOWNOACTIVATE = 4, SW_RESTORE = 9, WM_CLOSE = 0x10;
    const uint NOZORDER = 0x4, NOACTIVATE = 0x10, SHOWWINDOW = 0x40, ASYNC = 0x4000;

    readonly IntPtr _owner;
    RECT _before;
    public IntPtr Handle { get; }
    bool _shown;

    DockedWindow(IntPtr handle, IntPtr owner)
    {
        (Handle, _owner) = (handle, owner);
        GetWindowRect(handle, out _before);
    }

    /// <summary>The first visible window of a program (by process name) whose title passes.</summary>
    public static IntPtr Find(string process, Func<string, bool> title)
    {
        var ids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName(process)) { ids.Add((uint)p.Id); p.Dispose(); }
        IntPtr found = 0;
        if (ids.Count > 0)
            EnumWindows((h, _) =>
            {
                if (!IsWindowVisible(h)) return true;
                GetWindowThreadProcessId(h, out var pid);
                if (!ids.Contains(pid)) return true;
                var s = new StringBuilder(1024);
                GetWindowTextW(h, s, s.Capacity);
                if (!title(s.ToString())) return true;
                found = h;
                return false;
            }, 0);
        return found;
    }

    /// <summary>Takes a window over. Hidden while the owner changes, so its taskbar button goes too.</summary>
    public static DockedWindow Take(IntPtr handle, IntPtr owner)
    {
        if (IsIconic(handle) || IsZoomed(handle)) ShowWindowAsync(handle, SW_RESTORE);
        var d = new DockedWindow(handle, owner);
        ShowWindowAsync(handle, SW_HIDE);
        SetWindowLongPtrW(handle, GWLP_HWNDPARENT, owner);
        return d;
    }

    public bool Exists => IsWindow(Handle);
    /// <summary>On screen though we hid it: opened from somewhere else (the Start menu, a link).</summary>
    public bool ShownElsewhere => !_shown && IsWindowVisible(Handle);

    /// <summary>
    /// Puts it over an area, in screen pixels. Does nothing if it's there already, or while a mouse button is held (it may
    /// be being dragged by its own top bar: it goes back once let go).
    /// </summary>
    public void Place(RECT at, bool following = false)
    {
        if (at.R - at.L < 50 || at.B - at.T < 50) return;
        bool restore = IsIconic(Handle) || IsZoomed(Handle);
        if (_shown && !restore && IsWindowVisible(Handle) && GetWindowRect(Handle, out var r) && r.Equals(at)) return;
        if (!following && _shown && GetAsyncKeyState(1) < 0) return;
        if (restore) ShowWindowAsync(Handle, SW_SHOWNOACTIVATE);
        SetWindowPos(Handle, 0, at.L, at.T, at.R - at.L, at.B - at.T, (_shown ? NOZORDER : 0) | NOACTIVATE | SHOWWINDOW | ASYNC);
        _shown = true;
    }

    public bool IsAt(RECT at) => IsWindowVisible(Handle) && GetWindowRect(Handle, out var r) && r.Equals(at);

    public void Hide()
    {
        if (!_shown) return;
        _shown = false;
        ShowWindowAsync(Handle, SW_HIDE);
    }

    /// <summary>Lets it go: an ordinary window again, where it was before. <paramref name="close"/> asks it to close, as its X does.</summary>
    public void Release(bool close = false)
    {
        if (!Exists) return;
        ShowWindowAsync(Handle, SW_HIDE);
        SetWindowLongPtrW(Handle, GWLP_HWNDPARENT, 0);
        _shown = false;
        if (close) { PostMessageW(Handle, WM_CLOSE, 0, 0); return; }
        SetWindowPos(Handle, 0, _before.L, _before.T, _before.R - _before.L, _before.B - _before.T, SHOWWINDOW | ASYNC);
    }
}
