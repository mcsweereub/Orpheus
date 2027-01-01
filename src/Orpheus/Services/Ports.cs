using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orpheus.Interop;
using Orpheus.Modules;

namespace Orpheus.Services;

/// <summary>
/// What's serving on this PC, for the dashboard's panel: running Docker containers and the TCP ports programs are listening
/// on (Orpheus's modules are labelled). Windows system services are left out unless asked for, to keep it readable.
/// </summary>
static class Ports
{
    record Listener(int Port, string Address, int Pid, string Process);
    record Container(string Name, string Image, string Status, string Ports);

    static readonly HashSet<string> SystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Idle", "svchost", "lsass", "wininit", "services", "spoolsv", "smss", "csrss", "winlogon",
        "System Idle Process", "Registry", "MsMpEng", "NisSrv", "SearchIndexer", "jhi_service", "WUDFHost",
    };

    static DateTime _dockerAt;
    static (List<Container>? List, string? Note) _docker = (null, "looking");

    /// <summary>Docker is asked at most every 30 seconds.</summary>
    public static async Task<JsonNode?> Snapshot(bool showSystem)
    {
        var modules = ModuleManager.All.Where(h => h.State is ModuleState.Running or ModuleState.Starting).GroupBy(h => h.Port).ToDictionary(g => g.Key, g => g.First().Entry.Name);
        var ports = await Task.Run(() => ReadListeners(showSystem));
        if (DateTime.Now - _dockerAt > TimeSpan.FromSeconds(30)) { _dockerAt = DateTime.Now; _docker = await Task.Run(ReadDocker); }
        return JsonSerializer.SerializeToNode(new
        {
            note = _docker.List == null ? _docker.Note : null,
            docker = _docker.List?.Select(c => new { name = c.Name, status = c.Status, ports = ShortPorts(c.Ports) }),
            ports = ports.Take(60).Select(l => new { port = l.Port, who = modules.GetValueOrDefault(l.Port) ?? l.Process, module = modules.ContainsKey(l.Port), where = l.Address }),
        });
    }

    static List<Listener> ReadListeners(bool showSystem)
    {
        var names = new Dictionary<int, string>();
        string Name(int pid)
        {
            if (names.TryGetValue(pid, out var n)) return n;
            try { n = Process.GetProcessById(pid).ProcessName; } catch { n = pid == 4 ? "System" : $"PID {pid}"; }
            return names[pid] = n;
        }
        var list = new List<Listener>();
        foreach (var (port, addr, pid) in TcpTable.Listeners())
        {
            if (pid is 0 or 4 && !showSystem) continue;
            var name = Name(pid);
            if (!showSystem && SystemProcesses.Contains(name)) continue;
            list.Add(new Listener(port, addr, pid, name));
        }
        // One row per port: an app listening on both IPv4 and IPv6 shows once.
        return list.GroupBy(l => (l.Port, l.Pid))
                   .Select(g => g.OrderBy(l => l.Address == "local only" ? 1 : 0).First())
                   .OrderBy(l => l.Port).ToList();
    }

    static (List<Container>?, string?) ReadDocker()
    {
        try
        {
            var psi = new ProcessStartInfo("docker")
            {
                ArgumentList = { "ps", "--format", "{{.Names}}\t{{.Image}}\t{{.Status}}\t{{.Ports}}" },
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return (null, "not installed");
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return (null, "not answering"); }
            if (p.ExitCode != 0) return (null, errTask.Result.Contains("daemon", StringComparison.OrdinalIgnoreCase) || errTask.Result.Contains("pipe", StringComparison.OrdinalIgnoreCase) ? "not running" : "error");
            var list = outTask.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.TrimEnd('\r').Split('\t'))
                .Where(f => f.Length >= 3)
                .Select(f => new Container(f[0], f[1], f[2], f.Length > 3 ? f[3] : ""))
                .ToList();
            return (list, null);
        }
        catch (Win32Exception) { return (null, "not installed"); }
        catch (InvalidOperationException) { return (null, "not installed"); }
    }

    static string ShortPorts(string ports)
    {
        // "0.0.0.0:5432->5432/tcp, [::]:5432->5432/tcp" → "5432→5432"
        var parts = ports.Split(',', StringSplitOptions.TrimEntries)
            .Select(p => p.Contains("->") ? p[(p.LastIndexOf(':', p.IndexOf("->")) + 1)..].Replace("->", "→").Replace("/tcp", "") : "")
            .Where(p => p.Length > 0).Distinct();
        var s = string.Join(", ", parts);
        return s.Length == 0 ? "no ports" : s;
    }
}
