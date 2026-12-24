using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Orpheus.Services;

namespace Orpheus.Link;

/// <summary>A device on the tailnet. <paramref name="LastSeen"/> is UTC, null if Tailscale never recorded it.</summary>
public record Device(string Name, string Os, string Address, bool Online, DateTime? LastSeen, bool IsThis);

/// <summary>Reads Tailscale's state (never changes it): this PC's private address and the devices on the tailnet.</summary>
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

    /// <summary>`tailscale status --json`, or null if Tailscale isn't there or can't say. Also read by Accounts.</summary>
    internal static async Task<JsonDocument?> Status(TimeSpan timeout)
    {
        if (Exe() is not { } exe) return null;
        if (await Cli.Run(exe, ["status", "--json"], timeout) is not { } r) return null;
        try { return JsonDocument.Parse(r.Out); }
        catch (JsonException) { return null; }
    }

    /// <summary>The other Windows PCs on the tailnet: name, address and whether they're online. Empty if Tailscale can't say.</summary>
    public static async Task<List<(string Name, string Address, bool Online)>> OtherPcs()
    {
        using var doc = await Status(TimeSpan.FromSeconds(8));
        if (doc == null) return [];
        return ReadDevices(doc.RootElement).Where(d => !d.IsThis && d.Os == "Windows" && d.Address.Length > 0)
            .Select(d => (d.Name, d.Address, d.Online)).ToList();
    }

    /// <summary>Every device on the tailnet, this one first. Empty if Tailscale can't say.</summary>
    public static async Task<List<Device>> Devices()
    {
        using var doc = await Status(TimeSpan.FromSeconds(20));
        if (doc == null) return [];
        return ReadDevices(doc.RootElement).OrderByDescending(d => d.IsThis).ThenByDescending(d => d.Online)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static List<Device> ReadDevices(JsonElement root)
    {
        var list = new List<Device>();
        if (root.ValueKind != JsonValueKind.Object) return list;
        if (root.TryGetProperty("Self", out var self)) Add(self, true);
        if (root.TryGetProperty("Peer", out var peers) && peers.ValueKind == JsonValueKind.Object)
            foreach (var peer in peers.EnumerateObject()) Add(peer.Value, false);
        return list;

        void Add(JsonElement d, bool isThis)
        {
            if (d.ValueKind != JsonValueKind.Object) return;
            string Text(string name) => d.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var ip = d.TryGetProperty("TailscaleIPs", out var ips) && ips.ValueKind == JsonValueKind.Array
                ? ips.EnumerateArray().Select(x => x.GetString()).FirstOrDefault(x => IPAddress.TryParse(x, out var a) && InRange(a)) : null;
            // Phones often call themselves "localhost"; the name Tailscale gave them is better.
            var name = Text("HostName");
            if (name is "" or "localhost") name = Text("DNSName").Split('.')[0];
            if (name.Length == 0) name = ip ?? "Unnamed device";
            var os = Text("OS") switch
            {
                "windows" => "Windows", "iOS" => "iPhone or iPad", "android" => "Android", "macOS" => "Mac", "linux" => "Linux",
                var other => other,
            };
            // Go's zero date means Tailscale has never recorded it.
            DateTime? seen = d.TryGetProperty("LastSeen", out var l) && l.ValueKind == JsonValueKind.String &&
                             l.TryGetDateTimeOffset(out var when) && when.Year > 1 ? when.UtcDateTime : null;
            list.Add(new Device(name, os, ip ?? "", d.TryGetProperty("Online", out var on) && on.ValueKind == JsonValueKind.True, seen, isThis));
        }
    }
}
