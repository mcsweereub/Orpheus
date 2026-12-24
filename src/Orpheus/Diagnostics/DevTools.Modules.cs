#if DEBUG
using System.IO;
using System.Text;
using Orpheus.Models;
using Orpheus.Services;

namespace Orpheus.Diagnostics;

/// <summary>The end-to-end check of one module.</summary>
public static partial class DevTools
{
    /// <summary>
    /// --moduletest &lt;moduleFolder&gt; &lt;outDir&gt;: manifest validation cases, then a real start of the module's
    /// backend: health, token enforcement, page URL shape, and a clean stop (process tree gone, port free).
    /// </summary>
    public static async Task ModuleTestAsync(string moduleFolder, string dir)
    {
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        void Log(string s) => sb.AppendLine(s);
        void Check(bool ok, string what) => Log($"{(ok ? "pass" : "FAIL")}: {what}");

        try
        {
            ConfigService.Load();

            // --- manifest validation: each bad manifest must be rejected ---
            var bad = new Dictionary<string, string>
            {
                ["token on command line"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe","{token}"]},"ui":{"iframe":{"path":"/"}}}""",
                ["project outside folder"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","project":"..","command":["x.exe"]},"ui":{"iframe":{"path":"/"}}}""",
                ["token before #"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe"]},"ui":{"iframe":{"path":"/?t={token}"}}}""",
                ["protected env PATH"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe"],"env":{"PATH":"x"}},"ui":{"iframe":{"path":"/"}}}""",
                ["uv kind not uv"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"python-uv","command":["cmd.exe","/c","x"]},"ui":{"iframe":{"path":"/"}}}""",
                ["bad id"] = """{"manifestVersion":1,"id":"../x","name":"T","backend":{"kind":"exe","command":["x.exe"]},"ui":{"iframe":{"path":"/"}}}""",
                ["no iframe ui"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"exe","command":["x.exe"]},"ui":{}}""",
                ["unknown kind"] = """{"manifestVersion":1,"id":"t","name":"T","backend":{"kind":"powershell","command":["x"]},"ui":{"iframe":{"path":"/"}}}""",
            };
            foreach (var (name, json) in bad)
            {
                var f = Path.Combine(dir, "bad-" + string.Concat(name.Where(char.IsLetter)));
                Directory.CreateDirectory(f);
                File.WriteAllText(Path.Combine(f, Modules.ModuleManifest.FileName), json);
                try { Modules.ModuleManifest.Load(f); Check(false, $"rejects manifest: {name}"); }
                catch (InvalidDataException ex) { Check(true, $"rejects manifest: {name} ({ex.Message})"); }
            }

            // --- real module ---
            var m = Modules.ModuleManifest.Load(moduleFolder);
            Log($"Manifest ok: {m.Id} '{m.Name}' kind={m.Kind} cmd={m.CommandDisplay} ui={m.UiPath}");
            var entry = new ModuleEntry { Id = m.Id, Name = m.Name, Folder = m.ModuleFolder, ApprovedHash = "different" };
            var host = new Modules.ModuleHost(entry);

            bool asked = false;
            await host.StartAsync(_ => { asked = true; return false; });
            Check(asked && host.State == Modules.ModuleState.Failed, "changed manifest asks for approval and doesn't run when declined");

            entry.ApprovedHash = m.Hash;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            await host.StartAsync(_ => throw new InvalidOperationException("should not ask"));
            Log($"Start: state={host.State} port={host.Port} after {sw.Elapsed.TotalSeconds:0.0}s {host.Message}");
            Check(host.State == Modules.ModuleState.Running, "backend starts and passes its health check");

            if (host.State == Modules.ModuleState.Running)
            {
                var page = host.PageUri!;
                Check(!page.Query.Contains(host.Token) && page.Fragment.Contains(host.Token) && host.Token.Length >= 16,
                      $"token only in the URL fragment ({page.GetLeftPart(UriPartial.Path)}#token=…)");

                using var http = new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler { UseProxy = false });
                var noToken = await http.GetAsync(host.Origin + "/api/status");
                Check((int)noToken.StatusCode == 401, $"API refuses calls without the token ({(int)noToken.StatusCode})");
                var req = new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Get, host.Origin + "/api/status");
                req.Headers.Add("X-Hub-Token", host.Token);
                var withToken = await http.SendAsync(req);
                Check(withToken.IsSuccessStatusCode, $"API accepts calls with the token ({(int)withToken.StatusCode})");
                var html = await http.GetAsync(host.Origin + "/");
                Check(html.IsSuccessStatusCode, $"UI page is served ({(int)html.StatusCode})");

                Log($"Memory: {host.MemoryMb()} MB");
                int port = host.Port;
                host.Stop();
                await Task.Delay(1500);
                bool portFree;
                try { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, port); l.Start(); l.Stop(); portFree = true; }
                catch { portFree = false; }
                Check(host.State == Modules.ModuleState.Stopped && portFree, "stop ends the backend and frees its port");

                sw.Restart();
                await host.StartAsync(_ => throw new InvalidOperationException("should not ask"));
                Check(host.State == Modules.ModuleState.Running, $"starts again, with nothing to prepare this time ({sw.Elapsed.TotalSeconds:0.0} s)");
                host.Stop();
                if (m.Kind != "exe") Check(File.ReadAllLines(host.LogPath).Last(l => l.Contains("[hub] Command:")).EndsWith("(started directly)"), "started directly, without uv or dotnet beside it");
            }
            Log("DONE");
        }
        catch (Exception ex) { Log("FAILED: " + ex); }
        File.WriteAllText(Path.Combine(dir, "moduletest.txt"), sb.ToString());
    }
}
#endif
