using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Orpheus.Interop;

namespace Orpheus.Services;

/// <summary>
/// Which programs are using this PC, as Task Manager counts it: a program's processes together, processor time as a share of
/// every core, memory it has to itself. One system call reads every process (a few milliseconds), including Windows' own.
/// Nothing is kept or saved. Only read while the dashboard's "This PC" panel can be seen.
/// </summary>
public static class Programs
{
    public sealed record Row(string Name, double Cpu, double Mb);
    public sealed record Reading(int Cpu, int Mem, IReadOnlyList<Row> ByCpu, IReadOnlyList<Row> ByMem);

    const int Top = 6;
    static readonly object Gate = new();
    static Dictionary<(long Pid, long Started), long> _before = new();
    static long _at, _idle, _kernel, _user;

    /// <summary>Use since the last call. The first call (or <paramref name="restart"/>) only sets the starting point and returns null.</summary>
    public static Reading? Read(bool restart = false)
    {
        lock (Gate)
        {
            var now = new Dictionary<(long, long), long>();
            var cpu = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var mem = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var pid = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            long at = Environment.TickCount64;
            double span = (at - _at) * 1e4 * Environment.ProcessorCount; // in 100 ns, for every core
            foreach (var p in Processes())
            {
                now[(p.Pid, p.Started)] = p.Time;
                pid.TryAdd(p.Name, (int)p.Pid);
                mem[p.Name] = mem.GetValueOrDefault(p.Name) + p.Private / 1048576.0;
                // Something that started since then did all its work since then.
                long used = p.Time - _before.GetValueOrDefault((p.Pid, p.Started));
                cpu[p.Name] = cpu.GetValueOrDefault(p.Name) + (span > 0 ? Math.Max(0, 100.0 * used / span) : 0);
            }
            bool first = restart || _before.Count == 0 || span <= 0;
            (_before, _at) = (now, at);
            Native.GetSystemTimes(out var idle, out var kernel, out var user);
            long busy = kernel - _kernel + (user - _user), free = idle - _idle; // kernel time includes idle time
            (_idle, _kernel, _user) = (idle, kernel, user);
            if (first || now.Count == 0) return null;

            IReadOnlyList<Row> Rank(Dictionary<string, double> by, double least) => by.Where(x => x.Value >= least).OrderByDescending(x => x.Value).Take(Top)
                .Select(x => new Row(Name(x.Key, pid[x.Key]), Math.Round(Math.Min(100, cpu[x.Key]), 1), Math.Round(mem[x.Key]))).ToList();
            return new Reading(busy <= 0 ? 0 : (int)Math.Clamp(100.0 * (busy - free) / busy, 0, 100),
                MemoryWatch.Now() is { TotalMb: > 0 } m ? (int)(100 * (m.TotalMb - m.FreeMb) / m.TotalMb) : 0, Rank(cpu, 0.05), Rank(mem, 1));
        }
    }

    static string Name(string process, int pid) => process.ToLowerInvariant() switch
    {
        "system" or "registry" or "secure system" => "Windows",
        "svchost" => "Windows services",
        "memory compression" => "Compressed memory",
        "vmmem" or "vmmemwsl" => "Linux (WSL)",
        "dwm" => "Windows desktop",
        "msmpeng" => "Microsoft Defender",
        _ => Friendly(process, pid),
    };

    static readonly ConcurrentDictionary<string, string> FriendlyNames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The program's description from its exe (e.g. "Google Chrome"), falling back to the process name.</summary>
    static string Friendly(string processName, int pid)
    {
        if (FriendlyNames.TryGetValue(processName, out var cached)) return cached;
        string result = processName;
        if (pid > 0)
        {
            var h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h != IntPtr.Zero)
            {
                try
                {
                    var sb = new StringBuilder(1024);
                    int len = sb.Capacity;
                    if (QueryFullProcessImageName(h, 0, sb, ref len))
                    {
                        var desc = FileVersionInfo.GetVersionInfo(sb.ToString()).FileDescription?.Trim();
                        if (!string.IsNullOrEmpty(desc) && desc.Length <= 40) result = desc;
                    }
                }
                catch { }
                finally { Native.CloseHandle(h); }
            }
        }
        FriendlyNames[processName] = result;
        return result;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    readonly record struct One(long Pid, long Started, long Time, long Private, string Name);

    static List<One> Processes()
    {
        var list = new List<One>();
        for (int size = 1 << 20; size <= 1 << 26; size *= 2)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                int status = Native.NtQuerySystemInformation(Native.SystemProcessInformation, buffer, size, out _);
                if (status == Native.STATUS_INFO_LENGTH_MISMATCH) continue;
                if (status != 0) return list;
                for (var p = buffer; ; )
                {
                    // SYSTEM_PROCESS_INFORMATION, 64-bit.
                    long id = Marshal.ReadInt64(p, 80);
                    int bytes = (ushort)Marshal.ReadInt16(p, 56);
                    var text = Marshal.ReadIntPtr(p, 64);
                    if (id != 0 && bytes > 0 && text != IntPtr.Zero) // 0 is the idle time
                    {
                        var name = Marshal.PtrToStringUni(text, bytes / 2);
                        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
                        list.Add(new One(id, Marshal.ReadInt64(p, 32), Marshal.ReadInt64(p, 40) + Marshal.ReadInt64(p, 48), Marshal.ReadInt64(p, 8), name));
                    }
                    int next = Marshal.ReadInt32(p);
                    if (next == 0) return list;
                    p += next;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return list;
    }
}
