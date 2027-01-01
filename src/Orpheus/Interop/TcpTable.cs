using System.Net;
using System.Runtime.InteropServices;

namespace Orpheus.Interop;

/// <summary>Listening TCP sockets with their owning process (GetExtendedTcpTable; no admin needed).</summary>
static class TcpTable
{
    const int AF_INET = 2, AF_INET6 = 23, TCP_TABLE_OWNER_PID_LISTENER = 3;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    public static IEnumerable<(int Port, string Address, int Pid)> Listeners()
    {
        foreach (var af in new[] { AF_INET, AF_INET6 })
        {
            int size = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref size, true, af, TCP_TABLE_OWNER_PID_LISTENER, 0);
            if (size <= 0) continue;
            var buf = Marshal.AllocHGlobal(size);
            var rows = new List<(int, string, int)>();
            try
            {
                if (GetExtendedTcpTable(buf, ref size, true, af, TCP_TABLE_OWNER_PID_LISTENER, 0) != 0) continue;
                int n = Marshal.ReadInt32(buf);
                int rowSize = af == AF_INET ? 24 : 56;
                for (int i = 0; i < n; i++)
                {
                    var row = buf + 4 + i * rowSize;
                    if (af == AF_INET)
                    {
                        // state, localAddr, localPort, remoteAddr, remotePort, pid
                        uint addr = (uint)Marshal.ReadInt32(row, 4);
                        int port = Port(Marshal.ReadInt32(row, 8));
                        int pid = Marshal.ReadInt32(row, 20);
                        rows.Add((port, Describe(new IPAddress(addr)), pid));
                    }
                    else
                    {
                        // localAddr[16], scope, localPort, remoteAddr[16], scope, remotePort, state, pid
                        var bytes = new byte[16];
                        Marshal.Copy(row, bytes, 0, 16);
                        int port = Port(Marshal.ReadInt32(row, 20));
                        int pid = Marshal.ReadInt32(row, 52);
                        rows.Add((port, Describe(new IPAddress(bytes)), pid));
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
            foreach (var r in rows) yield return r;
        }
    }

    static int Port(int raw) => ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF);

    static string Describe(IPAddress a) =>
        IPAddress.IsLoopback(a) ? "local only" :
        a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any) ? "all networks" : "network only";
}
