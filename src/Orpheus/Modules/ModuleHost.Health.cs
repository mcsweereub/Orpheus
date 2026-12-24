using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using Orpheus.Interop;

namespace Orpheus.Modules;

/// <summary>Waiting for a backend to answer, and explaining it when one does not.</summary>
public sealed partial class ModuleHost
{
    async Task WaitUntilHealthy(ModuleManifest m, Process proc, int gen, Stopwatch clock)
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(3),
            MaxResponseContentBufferSize = 64 * 1024,
        };
        var limit = TimeSpan.FromSeconds(m.StartupTimeoutSeconds);
        var waitStart = clock.Elapsed;
        string last = "", lastLogged = "";
        var nextReport = TimeSpan.FromSeconds(10);
        while (clock.Elapsed - waitStart < limit)
        {
            if (gen != _generation) return;
            if (proc.HasExited)
            {
                int code = SafeExitCode(proc);
                throw new InvalidOperationException(
                    $"The backend exited during startup (exit code {code}{ExitCodeMeaning(code)}) after {clock.Elapsed.TotalSeconds:0} s." +
                    (OutputLines == 0 ? " It printed nothing first." : "") + TailText());
            }
            try
            {
                using var resp = await http.GetAsync(Origin + m.HealthPath);
                var body = await resp.Content.ReadAsStringAsync();
                if (!resp.IsSuccessStatusCode) last = $"{m.HealthPath} answered HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}";
                else
                {
                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;
                    var status = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("status", out var s) ? s.ToString() : null;
                    if (status == "ok")
                    {
                        // Make sure it's our backend answering, not some other program on the port.
                        if (root.TryGetProperty("app", out var app) && app.GetString() != m.Id)
                            throw new InvalidOperationException($"Another program (\"{app.GetString()}\") answered on port {Port}.{PortOwner(proc)}");
                        return;
                    }
                    last = $"{m.HealthPath} answered, but status was {(status == null ? "missing" : $"\"{Short(status)}\"")} instead of \"ok\"";
                }
            }
            catch (HttpRequestException ex) when (ex.InnerException is SocketException se)
            {
                last = se.SocketErrorCode == SocketError.ConnectionRefused
                    ? $"nothing is accepting connections on port {Port} yet"
                    : $"connection failed ({se.SocketErrorCode})";
            }
            catch (HttpRequestException ex) { last = $"request failed: {ex.Message}"; }
            catch (TaskCanceledException) { last = $"{m.HealthPath} didn't answer within 3 s"; }
            catch (JsonException) { last = $"{m.HealthPath} answered with something that isn't JSON"; }

            if (last != lastLogged) { Hub($"Health check: {last}."); lastLogged = last; }
            var waited = clock.Elapsed - waitStart;
            if (waited >= nextReport)
            {
                Hub($"Still waiting after {waited.TotalSeconds:0} s: process {proc.Id} is running, {OutputLines} lines of output so far.");
                nextReport += TimeSpan.FromSeconds(10);
            }
            var progress = $"Waiting for the backend to answer ({waited.TotalSeconds:0} of {m.StartupTimeoutSeconds} s).\nLast check: {last}.";
            if (progress != Message) SetState(ModuleState.Starting, progress);
            await Task.Delay(400);
        }
        throw new TimeoutException(
            $"The backend didn't become ready within {m.StartupTimeoutSeconds} seconds.\nLast check: {last}.{PortOwner(proc)}" +
            (OutputLines == 0 ? "\nIt printed nothing, so it may be stuck before its own code runs (for example installing packages)." : "") +
            LowMemoryHint() + TailText());
    }

    /// <summary>Who is listening on the module's port, to tell "never opened it" from "someone else has it".</summary>
    string PortOwner(Process proc)
    {
        try
        {
            var pids = Widgets.TcpTable.Listeners().Where(l => l.Port == Port).Select(l => l.Pid).Distinct().ToList();
            if (pids.Count == 0) return $"\nNothing is listening on port {Port}: the backend never opened it.";
            var ours = ProcessTree(proc.Id);
            if (pids.Any(ours.Contains)) return $"\nThe backend is listening on port {Port} but its health check isn't answering \"ok\".";
            var names = pids.Select(p => { try { using var o = Process.GetProcessById(p); return $"{o.ProcessName} (PID {p})"; } catch { return $"PID {p}"; } });
            return $"\nPort {Port} is held by another program: {string.Join(", ", names)}. Close it, or remove and re-add the module to get a new port.";
        }
        catch { return ""; }
    }

    /// <summary>The process and its descendants (uv starts python, which may start workers).</summary>
    static HashSet<int> ProcessTree(int root)
    {
        var tree = new HashSet<int> { root };
        try
        {
            var parents = Native.ParentProcessIds();
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var (pid, parent) in parents)
                    if (tree.Contains(parent) && tree.Add(pid)) grew = true;
            }
        }
        catch { }
        return tree;
    }

    static string ExitCodeMeaning(int code) => code switch
    {
        -1073741515 => ", a required DLL is missing",
        -1073741819 => ", it crashed (access violation)",
        -1073741510 => ", it was interrupted (Ctrl+C)",
        -1073740791 => ", it crashed (stack buffer overrun)",
        -1073741571 => ", it crashed (stack overflow)",
        -1 => "",
        1 => ", usually an error printed above",
        2 => ", usually a bad command or missing file",
        _ => "",
    };

    const ulong LowMemoryMb = 1536;

    static (ulong FreeMb, ulong TotalMb, uint Load)? Memory()
    {
        var m = new Native.MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<Native.MEMORYSTATUSEX>() };
        return Native.GlobalMemoryStatusEx(ref m) ? (m.ullAvailPhys >> 20, m.ullTotalPhys >> 20, m.dwMemoryLoad) : null;
    }

    static string MemoryText() => Memory() is { } m
        ? $"{m.FreeMb:N0} MB free of {m.TotalMb:N0} MB ({m.Load}% used)" +
          (m.FreeMb < LowMemoryMb ? " - low: programs start slowly when Windows is short of memory" : "")
        : "unknown";

    static string LowMemoryHint() => Memory() is { } m && m.FreeMb < LowMemoryMb
        ? $"\nYour PC is low on memory ({m.FreeMb:N0} MB free), which makes programs start slowly. Closing some apps should help."
        : "";

    static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s;
}
