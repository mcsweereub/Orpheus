using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Windows.Threading;
using Orpheus.Models;

namespace Orpheus.Services;

/// <summary>
/// Internet speed test against Cloudflare's public speed endpoints (speed.cloudflare.com, no key).
/// Measures latency, then download and upload over several parallel connections.
/// Tests only run when asked, because each one uses real data. The dashboard page draws the results.
/// </summary>
public sealed class InternetSpeed
{
    const string Host = "https://speed.cloudflare.com/";
    static readonly TimeSpan PhaseLength = TimeSpan.FromSeconds(8);
    static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(1.5); // ignore TCP slow start
    const int Streams = 4;
    const long DownloadCap = 250L * 1024 * 1024; // per test, so a fast line can't burn unlimited data
    const long UploadCap = 60L * 1024 * 1024;
    const int MaxHistory = 500; // a few years of daily tests; ~25 KB in the config
    const int UploadChunk = 2_000_000;

    static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.None,
        MaxConnectionsPerServer = Streams + 2,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    })
    { Timeout = TimeSpan.FromSeconds(30), DefaultRequestVersion = HttpVersion.Version11 };

    // Live state while a test runs.
    string _phase = "";
    long _bytes;
    long _lastTicks;
    Stopwatch _phaseClock = new();

    InternetSpeed() { }

    record Result(DateTime When, double Down, double Up, double Ping, double Jitter, string Server, long DataBytes);

    // ---------------------------------------------------------------- history, kept in the "history" setting

    static List<Result> History(WidgetConfig cfg)
    {
        var list = new List<Result>();
        foreach (var row in cfg.Settings.GetValueOrDefault("history", "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = row.Split(',');
            if (f.Length < 7 || !long.TryParse(f[0], out var unix)) continue;
            double D(int i) => double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= 0 and < 1e6 ? v : 0;
            long.TryParse(f[6], out var data);
            var server = f[5].Length <= 5 && f[5].All(char.IsLetter) ? f[5] : "";
            list.Add(new(DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime, D(1), D(2), D(3), D(4), server, data));
        }
        return list;
    }

    static void AddHistory(WidgetConfig cfg, Result r)
    {
        var list = History(cfg);
        list.Add(r);
        cfg.Settings["history"] = string.Join(";", list.TakeLast(MaxHistory).Select(x => string.Join(",",
            new DateTimeOffset(x.When).ToUnixTimeSeconds(),
            x.Down.ToString("0.##", CultureInfo.InvariantCulture), x.Up.ToString("0.##", CultureInfo.InvariantCulture),
            x.Ping.ToString("0.#", CultureInfo.InvariantCulture), x.Jitter.ToString("0.#", CultureInfo.InvariantCulture),
            x.Server, x.DataBytes)));
        ConfigService.Save();
    }

    /// <summary>The results saved in a speed test's settings, oldest first: time, Mbps down, Mbps up, ping.</summary>
    internal static List<double[]> ReadHistory(WidgetConfig cfg) =>
        History(cfg).Select(r => new double[] { new DateTimeOffset(r.When).ToUnixTimeSeconds(), r.Down, r.Up, r.Ping }).ToList();

    // ---------------------------------------------------------------- test

    /// <summary>
    /// Runs one test and saves it in <paramref name="cfg"/>. Returns what went wrong, or null. <paramref name="step"/> is told
    /// what's being measured and how far the whole test has got, several times a second. Call it on the UI thread.
    /// </summary>
    internal static async Task<string?> RunOnce(WidgetConfig cfg, Action<string, double> step)
    {
        var test = new InternetSpeed();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        timer.Tick += (_, _) => step(test._phase.ToLowerInvariant(), test.OverallProgress);
        timer.Start();
        try { await test.RunAsync(cfg); }
        catch (Exception ex)
        {
            return ex is HttpRequestException or IOException or TaskCanceledException
                ? "Couldn't reach the speed test server. Check your connection."
                : "Speed test failed: " + ex.Message;
        }
        finally { timer.Stop(); }
        return null;
    }

    double PhaseProgress => Math.Min(1, _phaseClock.Elapsed / PhaseLength);

    double OverallProgress => _phase switch { "Latency" => 0.04, "Download" => 0.05 + 0.475 * PhaseProgress, _ => 0.525 + 0.475 * PhaseProgress };

    async Task RunAsync(WidgetConfig cfg)
    {
        _phase = "Latency";
        var (ping, jitter, server) = await MeasureLatencyAsync();

        _phase = "Download";
        var (down, downBytes) = await MeasurePhaseAsync(DownloadLoop, DownloadCap);

        _phase = "Upload";
        var (up, upBytes) = await MeasurePhaseAsync(UploadLoop, UploadCap);

        AddHistory(cfg, new(DateTime.Now, down, up, ping, jitter, server, downBytes + upBytes));
    }

    /// <summary>Round trips of an empty request on a warm connection; median and jitter.</summary>
    static async Task<(double Ping, double Jitter, string Server)> MeasureLatencyAsync()
    {
        var times = new List<double>();
        string server = "";
        for (int i = 0; i < 11; i++)
        {
            var sw = Stopwatch.StartNew();
            using var resp = await Http.GetAsync(Host + "__down?bytes=0", HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            sw.Stop();
            if (i == 0) // first request includes DNS/TCP/TLS setup
            {
                if (resp.Headers.TryGetValues("colo", out var colo)) server = colo.FirstOrDefault() ?? "";
                continue;
            }
            // Prefer the server's own TCP round-trip measurement (Server-Timing: cfL4;desc="...rtt=µs..."):
            // it is pure network latency. Otherwise subtract Cloudflare's processing time from our timing.
            var timing = resp.Headers.TryGetValues("Server-Timing", out var st) ? st.SelectMany(v => v.Split(',')).ToList() : new();
            if (timing.Select(TcpRttMs).FirstOrDefault(ms => ms > 0) is var rtt and > 0)
                times.Add(rtt);
            else
                times.Add(Math.Max(1, sw.Elapsed.TotalMilliseconds - timing.Select(ServerDur).DefaultIfEmpty(0).Max()));
        }
        times.Sort();
        double median = times[times.Count / 2];
        double jitter = 0;
        for (int i = 1; i < times.Count; i++) jitter += Math.Abs(times[i] - times[i - 1]);
        jitter /= Math.Max(1, times.Count - 1);
        return (median, jitter, server);
    }

    static double TcpRttMs(string entry)
    {
        var m = System.Text.RegularExpressions.Regex.Match(entry, @"[?&]rtt=(\d{1,8})(?:&|""|$)");
        return entry.TrimStart().StartsWith("cfL4", StringComparison.Ordinal) && m.Success ? long.Parse(m.Groups[1].Value) / 1000.0 : 0;
    }

    static double ServerDur(string entry)
    {
        foreach (var part in entry.Split(';', StringSplitOptions.TrimEntries))
            if (part.StartsWith("dur=", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(part.AsSpan(4), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms is >= 0 and < 5000)
                return ms;
        return 0;
    }

    /// <summary>Counts bytes that have definitely crossed the network, and when that happened.</summary>
    void AddBytes(long n)
    {
        Interlocked.Add(ref _bytes, n);
        Interlocked.Exchange(ref _lastTicks, _phaseClock.Elapsed.Ticks);
    }

    /// <summary>Runs <paramref name="loop"/> on several connections for a fixed time and returns Mbps after warm-up.</summary>
    async Task<(double Mbps, long Bytes)> MeasurePhaseAsync(Func<long, CancellationToken, Task> loop, long cap)
    {
        Interlocked.Exchange(ref _bytes, 0);
        Interlocked.Exchange(ref _lastTicks, 0);
        _phaseClock = Stopwatch.StartNew();
        using var phase = new CancellationTokenSource(PhaseLength);

        long warmBytes = -1;
        var warm = Task.Delay(WarmUp, phase.Token).ContinueWith(_ => warmBytes = Interlocked.Read(ref _bytes),
            CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

        var workers = Enumerable.Range(0, Streams).Select(_ => Task.Run(async () =>
        {
            try { await loop(cap, phase.Token); }
            catch (Exception) when (phase.IsCancellationRequested) { } // the phase timer ended this stream
        })).ToArray();
        await Task.WhenAll(workers);

        // Measure to the last counted byte, not the phase end, so an upload cut off mid-request isn't undercounted.
        var elapsed = TimeSpan.FromTicks(Interlocked.Read(ref _lastTicks));
        long total = Interlocked.Read(ref _bytes);
        if (total == 0 || elapsed <= TimeSpan.Zero) throw new HttpRequestException("No data transferred.");
        if (warmBytes < 0 || elapsed <= WarmUp) // finished (cap hit) before warm-up: use everything
            return (total * 8 / elapsed.TotalSeconds / 1e6, total);
        return ((total - warmBytes) * 8 / (elapsed - WarmUp).TotalSeconds / 1e6, total);
    }

    async Task DownloadLoop(long cap, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (!ct.IsCancellationRequested && Interlocked.Read(ref _bytes) < cap)
        {
            using var resp = await Http.GetAsync(Host + "__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            await using var s = await resp.Content.ReadAsStreamAsync(ct);
            int n;
            while ((n = await s.ReadAsync(buffer, ct)) > 0)
            {
                AddBytes(n);
                if (Interlocked.Read(ref _bytes) >= cap) return;
            }
        }
    }

    async Task UploadLoop(long cap, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && Interlocked.Read(ref _bytes) < cap)
        {
            // Counted only once the server confirms receipt: bytes handed to the socket may still be
            // sitting in Windows' send buffer, which made early versions report far too high.
            using var content = new ZeroContent(UploadChunk);
            using var resp = await Http.PostAsync(Host + "__up", content, ct);
            resp.EnsureSuccessStatusCode();
            AddBytes(UploadChunk);
        }
    }

    /// <summary>Upload body of zeros, streamed without allocating the whole body.</summary>
    sealed class ZeroContent(int length) : HttpContent
    {
        static readonly byte[] Chunk = new byte[64 * 1024];

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            int left = length;
            while (left > 0)
            {
                int n = Math.Min(left, Chunk.Length);
                await stream.WriteAsync(Chunk.AsMemory(0, n), ct);
                left -= n;
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override bool TryComputeLength(out long len) { len = length; return true; }
    }
}
