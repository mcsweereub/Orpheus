using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Orpheus.Services;

namespace Orpheus.LocalAi;

/// <summary>An installed model, from /api/tags.</summary>
public sealed record OllamaModel(string Name, long Size, string Family, string Params, string Quant);

/// <summary>A model in memory, from /api/ps.</summary>
public sealed record LoadedModel(string Name, long Size, DateTime? ExpiresAt);

/// <summary>A chat message as Ollama takes it.</summary>
public sealed record ChatTurn(string Role, string Content);

/// <summary>How a reply went: tokens written, time spent writing them, and why it ended.</summary>
public sealed record ReplyStats(long EvalCount, long EvalNs, long PromptCount, long TotalNs, string DoneReason)
{
    public double TokensPerSecond => EvalNs > 0 ? EvalCount / (EvalNs / 1e9) : 0;
}

/// <summary>
/// Talks to Ollama's HTTP API (see https://github.com/ollama/ollama/blob/main/docs/api.md). Every call is async
/// and none touch the UI. The address comes from Settings → Local AI.
/// </summary>
public static class Ollama
{
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>Capture tool: never reach the network (the page shows sample data instead).</summary>
    public static bool Offline { get; set; }

    public static string BaseUrl
    {
        get
        {
            var a = ConfigService.Current.LocalAi.Address.Trim().TrimEnd('/');
            return Uri.TryCreate(a, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? u.GetLeftPart(UriPartial.Authority) : "http://127.0.0.1:11434";
        }
    }

    /// <summary>Model names go into JSON only, but keep them to what Ollama itself allows.</summary>
    public static bool IsValidName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 200 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':' or '/');

    static void CheckOnline()
    {
        if (Offline) throw new HttpRequestException("Ollama isn't contacted in capture mode.");
    }

    /// <summary>A request to this PC's Ollama, or to a paired PC's through Orpheus Link when Settings → Devices says so.</summary>
    static HttpRequestMessage Request(HttpMethod method, string path)
    {
        if (Remote() is not { } r) return new HttpRequestMessage(method, BaseUrl + path);
        var req = new HttpRequestMessage(method, r.Base + path);
        req.Headers.Add(Link.LinkNode.KeyHeader, r.Key);
        return req;
    }

    /// <summary>The paired PC whose models are used (so chats go to it), or null for this PC's own.</summary>
    public static string? RemotePc => Link.LinkService.Active && Link.LinkService.Node.State.OllamaFrom is { Length: > 0 } id
        ? Link.LinkService.Node.Peers.FirstOrDefault(p => p.Id == id)?.Name : null;

    static (string Base, string Key)? Remote() => Link.LinkService.Active ? Link.LinkService.Node.RemoteOllama() : null;

    static async Task<JsonNode?> GetJson(string path, TimeSpan timeout, CancellationToken ct = default)
    {
        CheckOnline();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = Request(HttpMethod.Get, path);
        using var r = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
        var body = await r.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode) throw new HttpRequestException(ErrorText(body, r.StatusCode));
        return JsonNode.Parse(body);
    }

    static async Task<string> Send(HttpMethod method, string path, object body, TimeSpan timeout, CancellationToken ct = default)
    {
        CheckOnline();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        using var req = Request(method, path);
        req.Content = JsonContent(body);
        using var r = await Http.SendAsync(req, cts.Token).ConfigureAwait(false);
        var text = await r.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode) throw new HttpRequestException(ErrorText(text, r.StatusCode));
        return text;
    }

    static StringContent JsonContent(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    static string ErrorText(string body, System.Net.HttpStatusCode code)
    {
        try { if (JsonNode.Parse(body)?["error"]?.GetValue<string>() is { Length: > 0 } e) return e; } catch (JsonException) { }
        return $"Ollama answered {(int)code} {code}.";
    }

    public static async Task<string> Version()
    {
        var j = await GetJson("/api/version", TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        return j?["version"]?.GetValue<string>() ?? "";
    }

    public static async Task<List<OllamaModel>> Tags()
    {
        var j = await GetJson("/api/tags", TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        var list = new List<OllamaModel>();
        foreach (var m in j?["models"]?.AsArray() ?? new JsonArray())
        {
            if (m == null) continue;
            var d = m["details"];
            list.Add(new OllamaModel(
                m["name"]?.GetValue<string>() ?? m["model"]?.GetValue<string>() ?? "",
                m["size"]?.GetValue<long>() ?? 0,
                d?["family"]?.GetValue<string>() ?? "",
                d?["parameter_size"]?.GetValue<string>() ?? "",
                d?["quantization_level"]?.GetValue<string>() ?? ""));
        }
        return list.Where(m => m.Name.Length > 0).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static async Task<List<LoadedModel>> Loaded()
    {
        var j = await GetJson("/api/ps", TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        var list = new List<LoadedModel>();
        foreach (var m in j?["models"]?.AsArray() ?? new JsonArray())
        {
            if (m == null) continue;
            DateTime? exp = DateTime.TryParse(m["expires_at"]?.GetValue<string>(), out var t) ? t : null;
            list.Add(new LoadedModel(m["name"]?.GetValue<string>() ?? "", m["size"]?.GetValue<long>() ?? 0, exp));
        }
        return list;
    }

    /// <summary>Loads a model into memory (an empty generate request), kept for the keep-alive setting.</summary>
    public static Task Load(string model) =>
        Send(HttpMethod.Post, "/api/generate", new Dictionary<string, object> { ["model"] = model, ["keep_alive"] = KeepAlive(), ["options"] = new { num_ctx = ContextSize() } }, TimeSpan.FromMinutes(5));

    /// <summary>Unloads a model now (keep_alive 0).</summary>
    public static Task Unload(string model) =>
        Send(HttpMethod.Post, "/api/generate", new Dictionary<string, object> { ["model"] = model, ["keep_alive"] = 0 }, TimeSpan.FromSeconds(30));

    public static Task Delete(string model) =>
        Send(HttpMethod.Delete, "/api/delete", new { model }, TimeSpan.FromSeconds(60));

    public static int ContextSize() => Math.Clamp(ConfigService.Current.LocalAi.ContextSize, 1024, 131072);

    /// <summary>The keep-alive setting as Ollama takes it: a duration string like "5m", or 0.</summary>
    public static object KeepAlive()
    {
        var k = ConfigService.Current.LocalAi.KeepAlive.Trim();
        if (k == "0" || k.Length == 0) return 0;
        return System.Text.RegularExpressions.Regex.IsMatch(k, "^[0-9]{1,4}(s|m|h)$") ? k : "5m";
    }

    /// <summary>
    /// Streams a chat reply. <paramref name="onText"/> gets each piece of the answer, <paramref name="onThinking"/>
    /// each piece of thinking (models that think, when allowed). Both run on a worker thread.
    /// </summary>
    public static async Task<ReplyStats> Chat(string model, IReadOnlyList<ChatTurn> messages, Action<string> onText, Action<string> onThinking, CancellationToken ct)
    {
        CheckOnline();
        bool think = ConfigService.Current.LocalAi.Think;
        try { return await ChatOnce(model, messages, think, onText, onThinking, ct).ConfigureAwait(false); }
        // Models that can't think reject the flag; ask again without it.
        catch (HttpRequestException ex) when (ex.Message.Contains("think", StringComparison.OrdinalIgnoreCase))
        {
            return await ChatOnce(model, messages, null, onText, onThinking, ct).ConfigureAwait(false);
        }
    }

    static async Task<ReplyStats> ChatOnce(string model, IReadOnlyList<ChatTurn> messages, bool? think, Action<string> onText, Action<string> onThinking, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }).ToList(),
            ["stream"] = true,
            ["keep_alive"] = KeepAlive(),
            ["options"] = new { num_ctx = ContextSize() },
        };
        if (think != null) body["think"] = think.Value;
        using var req = Request(HttpMethod.Post, "/api/chat");
        req.Content = JsonContent(body);
        using var r = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode)
            throw new HttpRequestException(ErrorText(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false), r.StatusCode));
        using var stream = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        ReplyStats stats = new(0, 0, 0, 0, "");
        long pieces = 0;
        try
        {
            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (line.Length == 0) continue;
                JsonNode? j;
                try { j = JsonNode.Parse(line); } catch (JsonException) { continue; }
                if (j?["error"]?.GetValue<string>() is { Length: > 0 } err) throw new HttpRequestException(err);
                if (j?["message"]?["thinking"]?.GetValue<string>() is { Length: > 0 } th) { pieces++; onThinking(th); }
                if (j?["message"]?["content"]?.GetValue<string>() is { Length: > 0 } text) { pieces++; onText(text); }
                if (j?["done"]?.GetValue<bool>() == true)
                {
                    stats = new ReplyStats(
                        j["eval_count"]?.GetValue<long>() ?? 0, j["eval_duration"]?.GetValue<long>() ?? 0,
                        j["prompt_eval_count"]?.GetValue<long>() ?? 0, j["total_duration"]?.GetValue<long>() ?? 0,
                        j["done_reason"]?.GetValue<string>() ?? "");
                    break;
                }
            }
        }
        // One that's stopped part way never gets its totals: each piece is about a token.
        finally { LocalUse.Add(stats.EvalCount > 0 ? stats.EvalCount + stats.PromptCount : pieces); }
        return stats;
    }

    /// <summary>One whole reply, no streaming (drafting a job title and prompt). <paramref name="json"/> asks for JSON output.</summary>
    public static async Task<string> Complete(string model, IReadOnlyList<ChatTurn> messages, bool json, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["messages"] = messages.Select(m => new { role = m.Role, content = m.Content }).ToList(),
            ["stream"] = false,
            ["keep_alive"] = KeepAlive(),
            ["options"] = new { num_ctx = ContextSize(), temperature = 0.2 },
            ["think"] = false,
        };
        if (json) body["format"] = "json";
        string text;
        try { text = await Send(HttpMethod.Post, "/api/chat", body, TimeSpan.FromMinutes(5), ct).ConfigureAwait(false); }
        catch (HttpRequestException ex) when (ex.Message.Contains("think", StringComparison.OrdinalIgnoreCase))
        {
            body.Remove("think");
            text = await Send(HttpMethod.Post, "/api/chat", body, TimeSpan.FromMinutes(5), ct).ConfigureAwait(false);
        }
        var done = JsonNode.Parse(text);
        LocalUse.Add((done?["eval_count"]?.GetValue<long>() ?? 0) + (done?["prompt_eval_count"]?.GetValue<long>() ?? 0));
        return done?["message"]?["content"]?.GetValue<string>() ?? "";
    }

    /// <summary>Downloads a model. <paramref name="progress"/> gets (status, fraction 0–1 or -1 when unknown) on a worker thread.</summary>
    public static async Task Pull(string model, Action<string, double> progress, CancellationToken ct)
    {
        CheckOnline();
        using var req = Request(HttpMethod.Post, "/api/pull");
        req.Content = JsonContent(new { model, stream = true });
        using var r = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!r.IsSuccessStatusCode)
            throw new HttpRequestException(ErrorText(await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false), r.StatusCode));
        using var reader = new StreamReader(await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), Encoding.UTF8);
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0) continue;
            JsonNode? j;
            try { j = JsonNode.Parse(line); } catch (JsonException) { continue; }
            if (j?["error"]?.GetValue<string>() is { Length: > 0 } err) throw new HttpRequestException(err);
            long total = j?["total"]?.GetValue<long>() ?? 0, done = j?["completed"]?.GetValue<long>() ?? 0;
            progress(j?["status"]?.GetValue<string>() ?? "", total > 0 ? (double)done / total : -1);
        }
    }

    // ---------- starting Ollama ----------

    /// <summary>The Ollama program: the Windows app (which runs the server from the tray), else ollama.exe on PATH.</summary>
    public static string? FindExe()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var p in new[] { Path.Combine(local, "Programs", "Ollama", "ollama app.exe"), Path.Combine(local, "Programs", "Ollama", "ollama.exe") })
            if (File.Exists(p)) return p;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                var p = Path.Combine(dir, "ollama.exe");
                if (Path.IsPathFullyQualified(p) && File.Exists(p)) return p;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    /// <summary>Starts Ollama if it isn't answering. Returns null when it's running, or what went wrong.</summary>
    public static async Task<string?> EnsureRunning()
    {
        if (Offline) return "Not started in capture mode.";
        try { await Version().ConfigureAwait(false); return null; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
        if (Remote() != null) return "Your other PC isn't answering with its models (Settings → Devices). Check that it's on, sharing them, and running Ollama.";
        if (FindExe() is not { } exe) return "Ollama isn't installed (get it from ollama.com).";
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! };
            // The tray app starts the server itself; the bare program needs "serve".
            if (Path.GetFileName(exe).Equals("ollama.exe", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add("serve");
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return "Couldn't start Ollama: " + ex.Message; }
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(500).ConfigureAwait(false);
            try { await Version().ConfigureAwait(false); return null; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
        }
        return "Ollama was started but isn't answering yet.";
    }
}
