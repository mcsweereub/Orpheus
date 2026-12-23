using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Orpheus.Interop;
using Orpheus.Services;

namespace Orpheus.Voice;

/// <summary>
/// Runs orpheus-voice.exe (src/voice-engine, built by scripts/build-voice.ps1 and carried inside Orpheus.exe), which does the
/// speaking and listening. It starts when first needed, talks to Orpheus over its own stdin and stdout only, and is closed
/// after three quiet minutes so the models' memory (up to about 900 MB) is given back. Used from the UI thread.
/// </summary>
public static class VoiceEngine
{
    const string Resource = "voice/orpheus-voice.exe.gz";
    static readonly TimeSpan IdleAfter = TimeSpan.FromMinutes(3);

    static Process? _proc;
    static StreamWriter? _in;
    static int _next;
    static DateTime _used;
    static DispatcherTimer? _idle;
    static readonly Lock Gate = new();
    static readonly ConcurrentDictionary<int, TaskCompletionSource<string>> Hearing = new();
    static readonly ConcurrentDictionary<int, Action<Chunk>> Speaking = new();

    /// <summary>A piece of speech (16-bit mono), or the end of it, perhaps with what went wrong.</summary>
    public readonly record struct Chunk(int Rate, string? Pcm, bool Done, string? Error);

    /// <summary>This copy of Orpheus was built with the voice engine in it.</summary>
    public static bool Included { get; } = Assembly.GetExecutingAssembly().GetManifestResourceInfo(Resource) != null;

    public static bool Running => _proc is { HasExited: false };

    /// <summary>
    /// Unpacks the engine to the voice folder and returns its path. The copy there is compared with the one inside
    /// Orpheus.exe each time before it's run, so one that's been changed is replaced, not started.
    /// </summary>
    static string Unpack()
    {
        using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource) ?? throw new InvalidOperationException("This copy of Orpheus was built without its voice.");
        using var gz = new GZipStream(res, CompressionMode.Decompress);
        using var mem = new MemoryStream();
        gz.CopyTo(mem);
        var bytes = mem.ToArray();
        var want = SHA256.HashData(bytes);
        Directory.CreateDirectory(VoiceModels.Folder);
        var path = Path.Combine(VoiceModels.Folder, "orpheus-voice.exe");
        if (File.Exists(path))
        {
            using var f = File.OpenRead(path);
            if (SHA256.HashData(f).AsSpan().SequenceEqual(want)) return path;
        }
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>
    /// Unpacks the engine ahead of time if its models are here: Windows takes a few seconds to check a program it hasn't
    /// seen, once, and that shouldn't be the first time you talk.
    /// </summary>
    public static void Prepare()
    {
        if (!Included || Running || !(VoiceModels.Ready("say") || VoiceModels.Ready("hear"))) return;
        Task.Run(() =>
        {
            try
            {
                lock (Gate)
                {
                    if (File.Exists(Path.Combine(VoiceModels.Folder, "orpheus-voice.exe")) || Running) return;
                    using var p = Process.Start(new ProcessStartInfo(Unpack()) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true }); // with nothing to do it ends at once
                    p?.WaitForExit(10_000);
                }
            }
            catch (Exception ex) when (IsExpected(ex)) { }
        });
    }

    static void Start()
    {
        if (Running) return;
        var psi = new ProcessStartInfo(Unpack())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8, WorkingDirectory = VoiceModels.Folder,
            ArgumentList = { Path.Combine(VoiceModels.Folder, "phonon"), Path.Combine(VoiceModels.Folder, "parakeet") },
        };
        var p = Process.Start(psi) ?? throw new InvalidOperationException("The voice didn't start.");
        JobObject.Add(p); // it never outlives Orpheus
        _proc = p;
        _in = p.StandardInput;
        p.OutputDataReceived += (_, e) => { if (e.Data != null) Read(e.Data); };
        p.ErrorDataReceived += (_, _) => { };
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) => Lost(p);
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        var ui = System.Windows.Application.Current.Dispatcher;
        ui.BeginInvoke(() =>
        {
            _idle ??= new DispatcherTimer(TimeSpan.FromSeconds(20), DispatcherPriority.Background, (_, _) =>
            {
                if (Hearing.IsEmpty && Speaking.IsEmpty && DateTime.Now - _used > IdleAfter) Stop();
            }, ui);
            _idle.Start();
        });
    }

    static void Lost(Process p)
    {
        if (_proc != null && _proc != p) return;
        foreach (var id in Hearing.Keys) if (Hearing.TryRemove(id, out var t)) t.TrySetException(new IOException("The voice stopped working. Try again."));
        foreach (var id in Speaking.Keys) if (Speaking.TryRemove(id, out var a)) a(new Chunk(0, null, true, "The voice stopped working. Try again."));
    }

    static void Read(string line)
    {
        JsonElement m;
        try { m = JsonDocument.Parse(line).RootElement; } catch (JsonException) { return; }
        if (!m.TryGetProperty("id", out var idv) || !idv.TryGetInt32(out int id)) return;
        string? error = m.TryGetProperty("error", out var ev) ? ev.GetString() : null;
        if (Hearing.TryGetValue(id, out var hear))
        {
            Hearing.TryRemove(id, out _);
            if (error != null) hear.TrySetException(new IOException(error)); else hear.TrySetResult(m.GetProperty("text").GetString() ?? "");
        }
        else if (Speaking.TryGetValue(id, out var say))
        {
            bool done = error != null || m.TryGetProperty("done", out _);
            if (done) Speaking.TryRemove(id, out _);
            say(done ? new Chunk(0, null, true, error) : new Chunk(m.GetProperty("rate").GetInt32(), m.GetProperty("pcm").GetString(), false, null));
        }
    }

    static void Send(object message)
    {
        lock (Gate)
        {
            Start();
            _used = DateTime.Now;
            _in!.WriteLine(JsonSerializer.Serialize(message));
            _in.Flush();
        }
    }

    /// <summary>Speaks a sentence or two: the sound arrives in pieces, off the UI thread, starting almost at once.</summary>
    public static void Say(string text, Action<Chunk> onChunk)
    {
        int id = Interlocked.Increment(ref _next);
        Speaking[id] = onChunk;
        double rate = ConfigService.Current.Voice.Speed;
        try { Send(new { cmd = "say", id, text = SpeechText.ForSpeaking(text), voice = VoiceModels.VoiceFile(VoiceModels.Chosen), speed = Math.Clamp(2 * (1 / rate - 1), -0.6, 0.6) }); }
        catch (Exception ex) when (IsExpected(ex)) { if (Speaking.TryRemove(id, out _)) onChunk(new Chunk(0, null, true, ex.Message)); }
    }

    public static void Hush() { if (Running && !Speaking.IsEmpty) try { Send(new { cmd = "hush" }); } catch (Exception ex) when (IsExpected(ex)) { } }

    /// <summary>What was said in this sound (16 kHz mono, 16-bit).</summary>
    public static Task<string> Hear(ReadOnlySpan<byte> pcm)
    {
        int id = Interlocked.Increment(ref _next);
        var t = Hearing[id] = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        try { Send(new { cmd = "hear", id, pcm = Convert.ToBase64String(pcm) }); }
        catch (Exception ex) when (IsExpected(ex)) { Hearing.TryRemove(id, out _); t.TrySetException(new IOException(ex.Message)); }
        return t.Task;
    }

    /// <summary>Starts the engine and loads a model ahead of time, off the UI thread, so the first words don't wait for it.</summary>
    public static void Warm(string what) => Task.Run(() => { try { Send(new { cmd = "warm", what }); } catch (Exception ex) when (IsExpected(ex)) { } });

    static bool IsExpected(Exception ex) => ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ObjectDisposedException;

    /// <summary>Ends the engine and gives its memory back.</summary>
    public static void Stop()
    {
        _idle?.Stop();
        var p = _proc;
        if (p == null) return;
        try { _in?.Close(); if (!p.WaitForExit(500)) p.Kill(); }
        catch (Exception ex) when (IsExpected(ex)) { }
        Lost(p);
        _proc = null;
        _in = null;
    }
}
