using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Orpheus.Interop;

namespace Orpheus.Claude;

/// <summary>
/// A question asked from the dashboard, answered there: one `claude -p` run with your own Claude Code login, streamed back
/// as it's written. A misheard question mustn't be able to do anything, so these runs can only read and search files in the
/// chat's folder (never .env files), with no commands, edits, web access or Orpheus's own tools; anything more is for the
/// Claude page, which can pick the same conversation up. Follow-up questions carry on the conversation.
/// </summary>
public sealed class QuickAsk
{
    const string Note =
        "The user is talking to you by voice from the dashboard of Orpheus, their personal desktop hub, and your answer is read " +
        "aloud. Answer in plain spoken English: no Markdown, lists, headings, code or web addresses, and usually one to four " +
        "short sentences. Their words come from dictation, so allow for misheard words. You can read and search files in the " +
        "current folder but can't change anything, run anything or go online here; if that's needed, say so and suggest " +
        "\"Open in Claude\" below your answer.";

    static readonly TimeSpan Longest = TimeSpan.FromMinutes(4);

    Process? _proc;
    int _turn;

    /// <summary>The conversation so far, for follow-ups and for opening it on the Claude page.</summary>
    public string? Session { get; private set; }

    public bool Busy => _proc is { HasExited: false };

    static ProcessStartInfo Command(string exe, string? session, string context)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exe, UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = ClaudeCode.WorkingFolder,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        if (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)) // npm installs
        {
            psi.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            foreach (var a in new[] { "/d", "/s", "/c", exe }) psi.ArgumentList.Add(a);
        }
        var args = new List<string>
        {
            "-p", "--output-format", "stream-json", "--verbose", "--include-partial-messages", "--permission-mode", "default",
            "--tools", "Read,Grep,Glob", "--disallowedTools", "Read(**/.env*)", "--strict-mcp-config",
            "--append-system-prompt", context.Length > 0 ? Note + " The dashboard says right now: " + context : Note,
        };
        if (ClaudeModels.Chat is { Length: > 0 } model) args.AddRange(["--model", model]);
        if (session != null) args.AddRange(["--resume", session]);
        foreach (var a in args) psi.ArgumentList.Add(a);
        foreach (var (k, v) in ClaudeCode.CleanEnvironment()) if (v == null) psi.Environment.Remove(k); else psi.Environment[k] = v;
        return psi;
    }

    /// <summary>Asks, reporting the whole answer so far each time it grows. Returns what went wrong, or null.</summary>
    public async Task<string?> Ask(string question, string context, Action<string> onText)
    {
        Stop();
        int turn = ++_turn;
        if (ClaudeCode.FindExe() is not { } exe) return "Claude Code isn't installed.";
        Process p;
        // Command lines can't hold control characters or, through cmd.exe, quotes and percent signs.
        context = new string(context.Where(c => !char.IsControl(c) && c is not ('"' or '%' or '^' or '&' or '|' or '<' or '>')).Take(1500).ToArray());
        try { p = Process.Start(Command(exe, Session, context)) ?? throw new InvalidOperationException("it didn't start"); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return "Couldn't start Claude Code: " + ex.Message; }
        JobObject.Add(p);
        _proc = p;
        using var late = new CancellationTokenSource(Longest);
        var said = new StringBuilder();
        string? error = null;
        bool finished = false;
        try
        {
            var err = p.StandardError.ReadToEndAsync(late.Token);
            await p.StandardInput.WriteAsync(question.AsMemory(), late.Token);
            p.StandardInput.Close();
            while (await p.StandardOutput.ReadLineAsync(late.Token) is { } line)
            {
                if (turn != _turn) return null;
                if (Read(line, said, out var problem, out var result)) onText(said.ToString().Trim());
                if (!result) continue;
                finished = true;
                error = problem;
                break;
            }
            if (!finished && turn == _turn)
            {
                var why = (await err).Trim();
                error = why.Length > 0 ? why[..Math.Min(300, why.Length)] : "Claude stopped before answering.";
            }
        }
        catch (OperationCanceledException) { error = "Claude took too long to answer."; }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { error = "Claude stopped before answering."; }
        finally
        {
            if (turn == _turn) { Kill(p); _proc = null; }
        }
        return turn == _turn ? error : null;
    }

    /// <summary>Takes in one line of stream-json. True if the answer grew; <paramref name="result"/> once it's complete.</summary>
    bool Read(string line, StringBuilder said, out string? problem, out bool result)
    {
        problem = null;
        result = false;
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            string S(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            if (S(r, "session_id") is { Length: > 0 } id && Guid.TryParse(id, out _)) Session = id;
            switch (S(r, "type"))
            {
                case "stream_event" when r.TryGetProperty("event", out var ev):
                    if (S(ev, "type") == "content_block_start" && said.Length > 0) said.Append(' '); // a new part, after looking something up
                    if (S(ev, "type") != "content_block_delta" || !ev.TryGetProperty("delta", out var d) || S(d, "type") != "text_delta") return false;
                    said.Append(S(d, "text"));
                    return true;
                case "result":
                    result = true;
                    if (r.TryGetProperty("is_error", out var bad) && bad.ValueKind == JsonValueKind.True) { problem = S(r, "result") is { Length: > 0 } t ? t : "Claude couldn't answer that."; return false; }
                    if (said.Length > 0) return false;
                    said.Append(S(r, "result"));
                    return said.Length > 0;
            }
        }
        catch (JsonException) { }
        return false;
    }

    static void Kill(Process p)
    {
        try { if (!p.WaitForExit(0)) p.Kill(true); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { }
        p.Dispose();
    }

    public void Stop()
    {
        _turn++;
        if (_proc is { } p) { _proc = null; Kill(p); }
    }

    /// <summary>Stop, and start the next question fresh.</summary>
    public void Forget() { Stop(); Session = null; }
}
