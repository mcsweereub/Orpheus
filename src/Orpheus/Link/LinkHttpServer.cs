using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Orpheus.Link;

public sealed class LinkRequest
{
    public string Method { get; init; } = "";
    public string Path { get; init; } = "";
    public Dictionary<string, string> Headers { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public IPAddress From { get; init; } = IPAddress.None;
    internal long Length;
    internal Stream Body = Stream.Null;

    public string? Header(string name) => Headers.GetValueOrDefault(name);

    public async Task<byte[]> ReadBody(int max, CancellationToken ct)
    {
        if (Length > max) throw new LinkHttpException(413, "That request is too large.");
        var buf = new byte[Length];
        await Body.ReadExactlyAsync(buf, ct).ConfigureAwait(false);
        Length = 0;
        return buf;
    }
}

public sealed class LinkResponse
{
    public int Status { get; init; } = 200;
    public string ContentType { get; init; } = "application/json";
    /// <summary>Known length, or null to stream until the connection closes.</summary>
    public long? Length { get; init; }
    public Func<Stream, CancellationToken, Task> Write { get; init; } = (_, _) => Task.CompletedTask;
    /// <summary>Runs once the response has been sent or has failed.</summary>
    public Action<bool>? Finished { get; init; }

    public static LinkResponse Json(object value, int status = 200)
    {
        var b = JsonSerializer.SerializeToUtf8Bytes(value, LinkData.Json);
        return new LinkResponse { Status = status, Length = b.Length, Write = (s, ct) => s.WriteAsync(b, ct).AsTask() };
    }

    public static LinkResponse Error(int status, string error) => Json(new { error }, status);
}

public sealed class LinkHttpException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// A deliberately small HTTP/1.1 server: one address, one request per connection. (Windows' own HTTP listener
/// needs administrator rights for any address but localhost, and ASP.NET would be a big extra runtime.)
/// It listens only on the address it's given and drops callers outside the allowed network before reading anything.
/// </summary>
public sealed class LinkHttpServer(IPAddress address, Func<IPAddress, bool> allowed, Func<LinkRequest, CancellationToken, Task<LinkResponse>> handle) : IDisposable
{
    const int MaxHead = 16 * 1024;
    static readonly TimeSpan HeadTimeout = TimeSpan.FromSeconds(10);

    readonly CancellationTokenSource _stop = new();
    readonly SemaphoreSlim _slots = new(16);
    TcpListener? _listener;

    public IPAddress Address => address;
    public int Port { get; private set; }

    public void Start(int port)
    {
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) throw new InvalidOperationException("The link never listens on every network.");
        var l = new TcpListener(address, port) { ExclusiveAddressUse = true };
        l.Start(16);
        _listener = l;
        Port = ((IPEndPoint)l.LocalEndpoint).Port;
        _ = Task.Run(Accept);
    }

    async Task Accept()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener!.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException) { return; }
            catch (SocketException) { if (_stop.IsCancellationRequested) return; await Task.Delay(200).ConfigureAwait(false); continue; }
            if (c.Client.RemoteEndPoint is not IPEndPoint from || !allowed(from.Address) || !_slots.Wait(0)) { c.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try { await Serve(c, from.Address).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
                finally { c.Dispose(); _slots.Release(); }
            });
        }
    }

    async Task Serve(TcpClient client, IPAddress from)
    {
        client.NoDelay = true;
        using var stream = client.GetStream();
        LinkRequest? req = null;
        LinkResponse resp;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            cts.CancelAfter(HeadTimeout);
            req = await ReadHead(stream, from, cts.Token).ConfigureAwait(false);
            // The address must be spelled out as ours, so a web page that points its own name here gets nothing.
            if (req.Header("Host") != $"{address}:{Port}" || req.Header("Origin") != null) throw new LinkHttpException(403, "Not allowed.");
            resp = await handle(req, _stop.Token).ConfigureAwait(false);
        }
        catch (LinkHttpException ex) { resp = LinkResponse.Error(ex.Status, ex.Message); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { resp = LinkResponse.Error(400, "That request can't be read."); }

        bool sent = false;
        try
        {
            var head = $"HTTP/1.1 {resp.Status} {(HttpStatusCode)resp.Status}\r\nContent-Type: {resp.ContentType}\r\nCache-Control: no-store\r\nConnection: close\r\n" +
                       (resp.Length is { } n ? $"Content-Length: {n}\r\n" : "") + "\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token).ConfigureAwait(false);
            await resp.Write(stream, _stop.Token).ConfigureAwait(false);
            await stream.FlushAsync(_stop.Token).ConfigureAwait(false);
            client.Client.Shutdown(SocketShutdown.Send);
            // Read what the caller still had to say (up to a point), or closing would cut off our answer.
            using var drain = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            drain.CancelAfter(TimeSpan.FromSeconds(3));
            var buf = new byte[8192];
            sent = true;
            for (int total = 0, r; total < 256 * 1024 && (r = await stream.ReadAsync(buf, drain.Token).ConfigureAwait(false)) > 0; total += r) { }
        }
        finally { resp.Finished?.Invoke(sent); }
    }

    static async Task<LinkRequest> ReadHead(NetworkStream stream, IPAddress from, CancellationToken ct)
    {
        var buf = new byte[MaxHead];
        int have = 0, end;
        while ((end = buf.AsSpan(0, have).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (have == buf.Length) throw new LinkHttpException(431, "The request's headers are too large.");
            int n = await stream.ReadAsync(buf.AsMemory(have), ct).ConfigureAwait(false);
            if (n == 0) throw new IOException("The caller hung up.");
            have += n;
        }
        var lines = Encoding.ASCII.GetString(buf, 0, end).Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || first[2] != "HTTP/1.1") throw new LinkHttpException(400, "That request can't be read.");
        var req = new LinkRequest { Method = first[0], Path = first[1], From = from };
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0 || line[0] is ' ' or '\t' || !req.Headers.TryAdd(line[..colon], line[(colon + 1)..].Trim())) throw new LinkHttpException(400, "That request can't be read.");
        }
        if (req.Header("Transfer-Encoding") != null) throw new LinkHttpException(411, "Send a Content-Length.");
        if (req.Header("Content-Length") is { } len)
        {
            if (!long.TryParse(len, System.Globalization.NumberStyles.None, null, out var v)) throw new LinkHttpException(400, "That request can't be read.");
            req.Length = v;
        }
        req.Body = new Prefixed(buf[(end + 4)..have], stream);
        return req;
    }

    /// <summary>The body bytes that arrived with the headers, then the rest of the connection.</summary>
    sealed class Prefixed(byte[] head, Stream rest) : Stream
    {
        int _at;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_at >= head.Length) return await rest.ReadAsync(buffer, ct).ConfigureAwait(false);
            int n = Math.Min(buffer.Length, head.Length - _at);
            head.AsMemory(_at, n).CopyTo(buffer);
            _at += n;
            return n;
        }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener?.Stop();
    }
}
