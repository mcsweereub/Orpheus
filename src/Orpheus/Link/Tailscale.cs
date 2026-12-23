using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace Orpheus.Link;

/// <summary>Reads Tailscale's state (never changes it): this PC's private address and the other PCs on the tailnet.</summary>
public static class Tailscale
{
    /// <summary>Tailscale gives every device an address in 100.64.0.0/10.</summary>
    public static bool InRange(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (a.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = a.GetAddressBytes();
        return b[0] == 100 && (b[1] & 0xC0) == 64;
    }

    /// <summary>
    /// This PC's Tailscale address, or null. The range alone isn't enough (mobile networks use it too),
    /// so the network adapter must also be Tailscale's.
    /// </summary>
    public static IPAddress? LocalAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            (n.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) || n.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(u => u.Address).FirstOrDefault(InRange);
        }
        catch (NetworkInformationException) { return null; }
    }

    static string? Exe()
    {
        var p = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
        return File.Exists(p) ? p : null;
    }

    public static bool Installed => Exe() != null;

    /// <summary>The other Windows PCs on the tailnet: name, address and whether they're online. Empty if Tailscale can't say.</summary>
    public static async Task<List<(string Name, string Address, bool Online)>> OtherPcs()
    {
        var list = new List<(string, string, bool)>();
        if (Exe() is not { } exe) return list;
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, ArgumentList = { "status", "--json" } };
            using var p = Process.Start(psi)!;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            string text;
            try { text = await p.StandardOutput.ReadToEndAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(); } catch (InvalidOperationException) { } return list; }
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("Peer", out var peers) || peers.ValueKind != JsonValueKind.Object) return list;
            foreach (var peer in peers.EnumerateObject().Select(x => x.Value))
            {
                if (!peer.TryGetProperty("OS", out var os) || os.GetString() != "windows") continue;
                var ip = peer.TryGetProperty("TailscaleIPs", out var ips) && ips.ValueKind == JsonValueKind.Array
                    ? ips.EnumerateArray().Select(x => x.GetString()).FirstOrDefault(x => IPAddress.TryParse(x, out var a) && InRange(a)) : null;
                if (ip == null) continue;
                list.Add((peer.TryGetProperty("HostName", out var h) ? h.GetString() ?? ip : ip, ip, peer.TryGetProperty("Online", out var on) && on.ValueKind == JsonValueKind.True));
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
        return list;
    }
}
